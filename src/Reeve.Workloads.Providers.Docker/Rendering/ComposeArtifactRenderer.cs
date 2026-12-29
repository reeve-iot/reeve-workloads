using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Network;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Abstractions.Rendering;
using Reeve.Workloads.Core.Rendering;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Providers.Docker;

namespace Reeve.Workloads.Providers.Docker.Rendering;

/// <summary>Renders a WorkloadDesiredSpec into a docker-compose file for the manual provider: one
/// service, image passed through verbatim, restart: unless-stopped, sorted env, host-published ports, mapped privileges, and PVC-backed volumes as named volumes using the same naming scheme the future docker provider will manage, so data survives a later adoption.</summary>
public sealed class ComposeArtifactRenderer : IWorkloadArtifactRenderer
{
    private const string ListItemPrefix = "      - ";
    /// <summary>The format this renderer declares: <c>compose</c>.</summary>
    public static WorkloadArtifactFormatId FormatId { get; } = WorkloadArtifactFormatId.Parse("compose");

    /// <inheritdoc />
    public WorkloadArtifactFormatId Format => FormatId;

    /// <inheritdoc />
    public bool IsSelfContained => true;

    /// <inheritdoc />
    public RenderedWorkloadArtifact Render(WorkloadDesiredSpec spec, WorkloadArtifactRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(options);

        var envEntries = WorkloadEnvRendering.Resolve(spec, options);
        var namedVolumes = ResolveNamedVolumes(spec);

        var sb = new StringBuilder();
        sb.Append("# Reeve workload compose file — ").Append(WorkloadArtifactEscaping.YamlPlainOrQuoted(spec.ResourceName)).Append('\n');
        sb.Append(NeedsVolumeHandOver(spec)
            ? "# docker compose create, hand the volumes to the volume group (see the notes), docker compose up -d\n"
            : "# docker compose up -d\n");
        sb.Append("services:\n");
        sb.Append("  ").Append(WorkloadArtifactEscaping.YamlPlainOrQuoted(spec.ResourceName)).Append(":\n");
        sb.Append("    image: ").Append(ComposeValue(spec.Image)).Append('\n');
        sb.Append("    restart: unless-stopped\n");

        AppendNetworkMode(sb, spec.Network);
        AppendServiceNetworks(sb, spec.Network);
        AppendEnvironment(sb, envEntries);
        AppendPorts(sb, spec);
        AppendPrivileges(sb, spec.Privileges, spec.AppArmorProfile);
        if (spec.ReadOnlyRootFilesystem)
        {
            sb.Append("    read_only: true\n");
        }

        AppendVolumeMounts(sb, spec, namedVolumes);

        AppendTopLevelVolumes(sb, namedVolumes);
        AppendTopLevelNetworks(sb, spec.Network);

        return new RenderedWorkloadArtifact
        {
            Format = Format,
            PrimaryContent = sb.ToString().TrimEnd('\n'),
            SecretOneLiner = null,
            Notes = BuildNotes(spec, envEntries),
        };
    }

    private static string ComposeValue(string? value)
        => WorkloadArtifactEscaping.YamlScalar(EscapeInterpolation(value));

    private static string ComposePlainOrQuotedValue(string? value)
        => WorkloadArtifactEscaping.YamlPlainOrQuoted(EscapeInterpolation(value));

    private static string? EscapeInterpolation(string? value)
        => value?.Replace("$", "$$", StringComparison.Ordinal);

    private static void AppendNetworkMode(StringBuilder sb, ResolvedNetwork? network)
    {
        if (network?.HostNetwork == true)
        {
            sb.Append("    network_mode: host\n");
        }
    }

    private static void AppendServiceNetworks(StringBuilder sb, ResolvedNetwork? network)
    {
        var attachments = ResolveAttachments(network);
        if (attachments.Count == 0)
        {
            return;
        }

        sb.Append("    networks:\n");
        sb.Append(ListItemPrefix).Append(DockerProviderConstants.DefaultNetworkName).Append('\n');
        foreach (var name in attachments)
        {
            sb.Append(ListItemPrefix).Append(ComposePlainOrQuotedValue(name)).Append('\n');
        }
    }

    private static void AppendTopLevelNetworks(StringBuilder sb, ResolvedNetwork? network)
    {
        var attachments = ResolveAttachments(network);
        if (attachments.Count == 0)
        {
            return;
        }

        sb.Append("networks:\n");
        sb.Append("  ").Append(DockerProviderConstants.DefaultNetworkName).Append(":\n");
        sb.Append("    name: ").Append(ComposeValue(DockerProviderConstants.DefaultNetworkName)).Append('\n');

        foreach (var name in attachments)
        {
            sb.Append("  ").Append(WorkloadArtifactEscaping.YamlPlainOrQuoted(name)).Append(":\n");
            sb.Append("    external: true\n");
            sb.Append("    name: ").Append(ComposeValue(name)).Append('\n');
        }
    }

    private static IReadOnlyList<string> ResolveAttachments(ResolvedNetwork? network)
    {
        if (network is null || network.HostNetwork || network.Mode != WorkloadNetworkMode.OperatorNetwork)
        {
            return [];
        }

        return network.Attachments;
    }

    private static void AppendEnvironment(StringBuilder sb, IReadOnlyList<WorkloadEnvRendering.RenderedEnvEntry> env)
    {
        if (env.Count == 0)
        {
            return;
        }

        sb.Append("    environment:\n");
        foreach (var e in env)
        {
            sb.Append("      ")
                .Append(WorkloadArtifactEscaping.YamlScalar(e.Name))
                .Append(": ")
                .Append(ComposeValue(e.Value))
                .Append('\n');
        }
    }

    private static void AppendPorts(StringBuilder sb, WorkloadDesiredSpec spec)
    {
        if (spec.Network?.HostNetwork == true)
        {
            return;
        }

        var published = (spec.Network?.Ports ?? [])
            .Where(p => p.HostPort is not null)
            .OrderBy(p => p.HostPort!.Value)
            .ThenBy(p => p.Port)
            .ToList();

        if (published.Count == 0)
        {
            return;
        }

        sb.Append("    ports:\n");
        foreach (var p in published)
        {
            var proto = p.Protocol.Equals("udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp";
            sb.Append("      - \"")
              .Append(p.HostPort!.Value.ToString(CultureInfo.InvariantCulture))
              .Append(':')
              .Append(p.Port.ToString(CultureInfo.InvariantCulture))
              .Append('/')
              .Append(proto)
              .Append("\"\n");
        }
    }

    private static void AppendPrivileges(StringBuilder sb, ResolvedPrivileges? priv, string? appArmorProfile)
    {
        sb.Append("    cap_drop:\n");
        sb.Append("      - ALL\n");
        sb.Append("    security_opt:\n");
        sb.Append(ListItemPrefix).Append(DockerPrivilegeRenderer.NoNewPrivileges).Append(":true\n");
        if (appArmorProfile is not null)
        {
            sb.Append(ListItemPrefix).Append(ComposeValue(DockerPrivilegeRenderer.AppArmorSecurityOption(appArmorProfile))).Append('\n');
        }

        if (DockerPrivilegeRenderer.ContainerUser(priv) is { } user)
        {
            sb.Append("    user: ").Append(ComposeValue(user)).Append('\n');
        }

        if (priv is null)
        {
            return;
        }

        if (priv.Privileged)
        {
            sb.Append("    privileged: true\n");
        }

        if (priv.Capabilities.Count > 0)
        {
            sb.Append("    cap_add:\n");
            foreach (var cap in priv.Capabilities.OrderBy(c => c, StringComparer.Ordinal))
            {
                sb.Append(ListItemPrefix).Append(ComposePlainOrQuotedValue(cap)).Append('\n');
            }
        }

        var devices = new List<string>(priv.DevicePaths.Where(p => !string.IsNullOrEmpty(p)));
        if (priv.TunDevice)
        {
            devices.Add("/dev/net/tun");
        }

        if (devices.Count > 0)
        {
            sb.Append("    devices:\n");
            foreach (var dev in devices.OrderBy(d => d, StringComparer.Ordinal))
            {
                sb.Append(ListItemPrefix).Append(ComposeValue($"{dev}:{dev}")).Append('\n');
            }
        }

        var groups = DockerSupplementaryGroups.For(priv);
        if (groups.Count > 0)
        {
            sb.Append("    group_add:\n");
            foreach (var gid in groups)
            {
                sb.Append("      - \"").Append(gid.ToString(CultureInfo.InvariantCulture)).Append("\"\n");
            }
        }
    }

    private readonly record struct NamedVolume(string VolumeName, string MountPath, bool ExistingClaim, bool ReadOnly);

    private static List<NamedVolume> ResolveNamedVolumes(WorkloadDesiredSpec spec)
        => spec.Volumes
            .Select(v => new NamedVolume(
                v.ExistingClaim && !string.IsNullOrWhiteSpace(v.ResourceName)
                    ? v.ResourceName
                    : DockerResourceNamer.Instance.VolumeName(
                        new WorkloadNamingSubject
                        {
                            GroupId = spec.GroupId,
                            WorkloadId = spec.WorkloadId,
                            Inst8 = spec.Inst8,
                        },
                        v.Id),
                v.MountPath,
                v.ExistingClaim && !string.IsNullOrWhiteSpace(v.ResourceName),
                DockerContainerManager.IsReadOnlyAccessMode(v.AccessMode)))
            .OrderBy(v => v.VolumeName, StringComparer.Ordinal)
            .ToList();

    private static void AppendVolumeMounts(StringBuilder sb, WorkloadDesiredSpec spec, IReadOnlyList<NamedVolume> named)
    {
        var lines = new List<string>();
        foreach (var v in named)
        {
            lines.Add(ListItemPrefix + ComposeValue(v.ReadOnly ? $"{v.VolumeName}:{v.MountPath}:ro" : $"{v.VolumeName}:{v.MountPath}"));
        }

        var nodeLocalState = spec.Privileges?.NodeLocalState;
        if (nodeLocalState is { } nls && !string.IsNullOrEmpty(nls.HostPath))
        {
            lines.Add(ListItemPrefix + ComposeValue($"{nls.HostPath}:{nls.HostPath}"));
        }

        var dbus = spec.Privileges?.DbusHostPath;
        if (!string.IsNullOrEmpty(dbus))
        {
            lines.Add(ListItemPrefix + ComposeValue($"{dbus}:{dbus}:ro"));
        }

        foreach (var hp in spec.Privileges?.HostPaths ?? [])
        {
            if (!string.IsNullOrEmpty(hp.HostPath) && !string.IsNullOrEmpty(hp.MountPath))
            {
                lines.Add(ListItemPrefix + ComposeValue($"{hp.HostPath}:{hp.MountPath}:ro"));
            }
        }

        foreach (var scratch in spec.ScratchMounts)
        {
            lines.Add(ScratchMountLine(scratch));
        }

        if (lines.Count == 0)
        {
            return;
        }

        sb.Append("    volumes:\n");
        foreach (var line in lines)
        {
            sb.Append(line).Append('\n');
        }
    }

    private static string ScratchMountLine(ResolvedScratchMount scratch) => scratch.Medium switch
    {
        ScratchMedium.Memory => ListItemPrefix + "type: tmpfs\n"
            + "        target: " + ComposeValue(scratch.MountPath) + "\n"
            + "        tmpfs:\n"
            + "          size: " + scratch.SizeBytes.ToString(CultureInfo.InvariantCulture),
        ScratchMedium.Disk => ListItemPrefix + "type: volume\n"
            + "        target: " + ComposeValue(scratch.MountPath),
        _ => throw new ArgumentOutOfRangeException(nameof(scratch), scratch.Medium, null),
    };

    private static void AppendTopLevelVolumes(StringBuilder sb, IReadOnlyList<NamedVolume> named)
    {
        if (named.Count == 0)
        {
            return;
        }

        sb.Append("volumes:\n");
        foreach (var v in named)
        {
            sb.Append("  ").Append(WorkloadArtifactEscaping.YamlPlainOrQuoted(v.VolumeName)).Append(":\n");
            if (v.ExistingClaim)
            {
                sb.Append("    external: true\n");
            }

            sb.Append("    name: ").Append(ComposeValue(v.VolumeName)).Append('\n');
        }
    }

    private static List<string> BuildNotes(
        WorkloadDesiredSpec spec, IReadOnlyList<WorkloadEnvRendering.RenderedEnvEntry> env)
    {
        var notes = new List<string>
        {
            "This compose file may contain the workload's credentials in plaintext — restrict it: chmod 600 the compose file.",
            "The image is pinned by digest (ref@digest); Reeve cannot verify your out-of-band pull path — ensure the digest is reachable from this host.",
        };

        notes.AddRange(SecretPlaceholderNotes(env));
        notes.AddRange(NamedVolumeNotes(spec));
        notes.AddRange(FsGroupNotes(spec));
        notes.AddRange(HostNetworkPortNotes(spec.Network));
        notes.AddRange(AttachmentNotes(spec.Network));
        notes.AddRange(UnwiredNetworkFeatureNotes(spec.Network));
        notes.AddRange(ResourceConstraintNotes(spec.Resources));
        notes.AddRange(HttpHealthNotes(spec.Health));
        notes.AddRange(ReplicaNotes(spec));
        notes.AddRange(DiskScratchNotes(spec));

        return notes;
    }

    private static IEnumerable<string> SecretPlaceholderNotes(IReadOnlyList<WorkloadEnvRendering.RenderedEnvEntry> env)
    {
        var placeholders = env.Where(e => e.IsSecretPlaceholder).Select(e => e.Name).ToList();
        if (placeholders.Count > 0)
        {
            yield return "Set these secret values yourself before `docker compose up`: " + string.Join(", ", placeholders) + ".";
        }
    }

    private static IEnumerable<string> NamedVolumeNotes(WorkloadDesiredSpec spec)
    {
        if (spec.Volumes.Count > 0)
        {
            yield return "Named volumes use the Reeve docker naming scheme (reeve-{pluginTypeId}-{volumeId}-{inst8}); "
                + "a later docker-provider adoption reuses the same volumes in place.";
        }
    }

    private static bool NeedsVolumeHandOver(WorkloadDesiredSpec spec)
        => spec.Privileges?.FsGroup is not null && spec.Volumes.Count > 0;

    private static IEnumerable<string> FsGroupNotes(WorkloadDesiredSpec spec)
    {
        if (NeedsVolumeHandOver(spec) && spec.Privileges?.FsGroup is { } fsGroup)
        {
            yield return "Compose cannot hand a volume to a group. Run `docker compose create` first: creating the container gives an "
                + "empty volume the owner, the mode and the files of the image's directory at that path. Then make each named volume's root "
                + "group-owned by gid " + fsGroup.ToString(CultureInfo.InvariantCulture)
                + " with g+rwx and the setgid bit, give that gid read and write access to the files in it, and run `docker compose up` "
                + "(a docker-provider install does this before every start); group_add gives the service that gid.";
        }
    }

    private static IEnumerable<string> HostNetworkPortNotes(ResolvedNetwork? network)
    {
        if (network is { HostNetwork: true } && network.Ports.Any(p => p.HostPort is not null))
        {
            var hostPorts = network.Ports
                .Where(p => p.HostPort is not null)
                .Select(p => p.HostPort!.Value.ToString(CultureInfo.InvariantCulture))
                .OrderBy(p => p, StringComparer.Ordinal);
            yield return "Under host networking the published ports (" + string.Join(", ", hostPorts) + ") are exposed "
                + "implicitly on the host — no `ports:` block is emitted because Docker rejects publishing ports on a "
                + "`network_mode: host` container (conflicting options: port publishing and the container network mode).";
        }
    }

    private static IEnumerable<string> AttachmentNotes(ResolvedNetwork? network)
    {
        var attachments = ResolveAttachments(network);
        if (attachments.Count > 0)
        {
            yield return ManualArtifactNetworkNotes.Disclosure(attachments);
            yield return "Each attached network is declared `external: true`, so it MUST already exist on this host under "
                + "exactly that name before `docker compose up` — compose will refuse to start rather than invent a "
                + "look-alike network without your parent-interface/VLAN configuration. The Reeve shared network `"
                + DockerProviderConstants.DefaultNetworkName + "` is retained alongside the attachment(s): that is "
                + "how the sidecar reaches its host's endpoints, so do not remove it from the service.";
        }
    }

    private static IEnumerable<string> UnwiredNetworkFeatureNotes(ResolvedNetwork? net)
    {
        if (net is not null && !net.HostNetwork && (net.Mdns || net.Ipv6Required))
        {
            var needs = new List<string>();
            if (net.Mdns) needs.Add("mDNS discovery");
            if (net.Ipv6Required) needs.Add("IPv6");
            yield return "This workload requests " + string.Join(" and ", needs)
                + " but is not host-networked — full macvlan/IPv6 compose config is out of scope; "
                + "wire a macvlan/IPv6-enabled network yourself if the sidecar needs it.";
        }
    }

    private static IEnumerable<string> DiskScratchNotes(WorkloadDesiredSpec spec)
    {
        foreach (var scratch in spec.ScratchMounts.Where(m => m.Medium == ScratchMedium.Disk))
        {
            yield return "The scratch directory " + scratch.MountPath + " is disk-backed and compose mounts it as an "
                + "anonymous volume without the " + scratch.Size + " bound, which compose cannot enforce. Compose keeps an "
                + "anonymous volume across 'up' recreation unless 'up' is run with -V (--renew-anon-volumes), and "
                + "'down -v' removes it. The Docker provider refuses a disk-backed scratch directory.";
        }
    }

    private static IEnumerable<string> ReplicaNotes(WorkloadDesiredSpec spec)
    {
        if (spec.Replicas > 1)
        {
            yield return "This workload asks for " + spec.Replicas.ToString(CultureInfo.InvariantCulture)
                + " replicas, and the compose file runs one: copies on one host would collide on its container name and "
                + "published ports. Run it on Kubernetes for more than one.";
        }
    }

    private static IEnumerable<string> HttpHealthNotes(WorkloadHealth health)
    {
        if (health.Mode != WorkloadHealthMode.Http || health.Http is not { } http)
        {
            yield break;
        }

        var paths = new List<string>();
        if (!string.IsNullOrEmpty(http.LivenessPath)) paths.Add($"liveness {http.LivenessPath}");
        if (!string.IsNullOrEmpty(http.ReadinessPath)) paths.Add($"readiness {http.ReadinessPath}");
        if (paths.Count == 0)
        {
            yield break;
        }
        yield return "This workload's health is an http probe on port " + http.Port.ToString(CultureInfo.InvariantCulture)
            + " (" + string.Join(", ", paths) + "), and no `healthcheck:` is emitted: compose runs a check inside the "
            + "container, and Reeve cannot know which http client the image ships. Add a `healthcheck:` that requests "
            + "these paths with a tool the image contains, or `docker compose ps` reports the service up whether it answers or not.";
    }

    private static IEnumerable<string> ResourceConstraintNotes(ResolvedResources? r)
    {
        if (r is null)
        {
            yield break;
        }

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.RequestsCpu)) parts.Add($"cpu request {r.RequestsCpu}");
        if (!string.IsNullOrWhiteSpace(r.RequestsMemory)) parts.Add($"memory request {r.RequestsMemory}");
        if (!string.IsNullOrWhiteSpace(r.LimitsCpu)) parts.Add($"cpu limit {r.LimitsCpu}");
        if (!string.IsNullOrWhiteSpace(r.LimitsMemory)) parts.Add($"memory limit {r.LimitsMemory}");
        if (parts.Count > 0)
        {
            yield return "Declared resource constraints (" + string.Join(", ", parts) + ") are NOT emitted — compose resource "
                + "syntax is version-sensitive; add `mem_limit`/`cpus` or a `deploy.resources` block to match.";
        }
    }
}
