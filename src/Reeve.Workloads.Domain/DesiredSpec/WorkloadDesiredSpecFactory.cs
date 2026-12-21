using System.Text.Json;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Abstractions.Providers;

using Reeve.Workloads.Domain.Network;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>The pure heart of the reconciler's desired-state computation: <see cref="Compute"/> returns a fully
/// resolved, provider-agnostic spec with a stable hash. PURE — no DB, no I/O, no clock; the caller hands it all in.</summary>
public static class WorkloadDesiredSpecFactory
{
    /// <summary>Env var name for the injected SpecHash — present on EVERY workload implicitly.</summary>
    public const string SpecHashEnv = "REEVE_SPEC_HASH";

    /// <summary>Env var name for the injected app/module VERSION — the value a running workload may report to
    /// its host, which a host's certifier can compare against the update's ToVersion. EXCLUDED from the SpecHash.</summary>
    public const string AppVersionEnv = "REEVE_APP_VERSION";

    /// <summary>Reserved resolved-parameter PREFIX carrying an operator-requested UPWARD volume size override,
    /// <c>volumeSize.{volumeId}</c>. Written ONLY by the upward-only save gate; a raw parameter edit rejects it.</summary>
    public const string VolumeSizeOverrideParameterPrefix = "volumeSize.";

    /// <summary>Computes the desired spec for one workload instance. <paramref name="installationId"/> feeds the
    /// installation label; <paramref name="provider"/> is the effective active provider, and
    /// <paramref name="namer"/> is that provider's naming seam — resolved from the namer registry, never
    /// reconstructed here.</summary>
    public static WorkloadDesiredSpec Compute(
        WorkloadManifest workload,
        WorkloadOrchestratorSettings settings,
        IReadOnlyDictionary<string, string?> resolvedParameters,
        WorkloadBootstrapContext bootstrap,
        WorkloadProviderDescriptor provider,
        IWorkloadResourceNamer namer,
        Guid pluginInstanceId,
        string pluginTypeId,
        Guid instanceId,
        string installationId,
        ProductImageOptions? productImages = null)
        => ComputeWithParameterReferences(workload, settings, resolvedParameters, null, bootstrap, provider, namer,
            pluginInstanceId, pluginTypeId, instanceId, installationId, productImages);

    /// <summary>Computes a desired spec from resolved values while hashing the opaque parameter references that
    /// produced them. The resolved secret values remain only in secret material and never enter the hash.</summary>
    public static WorkloadDesiredSpec ComputeWithParameterReferences(
        WorkloadManifest workload,
        WorkloadOrchestratorSettings settings,
        IReadOnlyDictionary<string, string?> resolvedParameters,
        IReadOnlyDictionary<string, string?>? parameterReferencesForHash,
        WorkloadBootstrapContext bootstrap,
        WorkloadProviderDescriptor provider,
        IWorkloadResourceNamer namer,
        Guid pluginInstanceId,
        string pluginTypeId,
        Guid instanceId,
        string installationId,
        ProductImageOptions? productImages = null)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(resolvedParameters);
        ArgumentNullException.ThrowIfNull(bootstrap);
        ArgumentNullException.ThrowIfNull(namer);

        var inst8 = WorkloadInstance.ComputeInst8(instanceId);
        var subject = new WorkloadNamingSubject
        {
            GroupId = pluginTypeId,
            WorkloadId = workload.Id,
            Inst8 = inst8,
        };

        var image = ResolveImage(workload.Image, settings, productImages);

        var resources = ResolveResources(workload.Resources, resolvedParameters);

        var degradations = new List<WorkloadFeatureDegradation>();

        var network = ResolveNetwork(workload.Network, resolvedParameters, provider, degradations);

        var privileges = DegradeDeviceResources(
            ResolvePrivileges(workload, provider, pluginTypeId, resolvedParameters), provider, degradations);

        var userNamespace = ResolveUserNamespace(resolvedParameters, provider, network, privileges, degradations);

        var appArmorProfile = ResolveAppArmorProfile(resolvedParameters, provider, degradations);

        var nodeSelector = ResolveNodeSelector(workload, resolvedParameters);

        var volumes = ResolveVolumes(workload, namer, subject, resolvedParameters);

        var configMapMounts = ResolveConfigMapMounts(workload, resolvedParameters);

        var env = ResolveEnv(workload, resolvedParameters, bootstrap, out var secretMaterial);

        var unsupportedPodPatch = workload.UnsupportedPodPatch is { } patch
            ? new UnsupportedPodPatchSpec { PatchJson = patch.Body.GetRawText() }
            : null;

        var kind = DegradeKind(workload.Kind, provider, degradations);
        DegradePlacement(resources, nodeSelector, volumes, provider, degradations);
        var scratchMounts = ResolveScratchMounts(workload);
        DegradeDiskScratch(scratchMounts, provider, degradations);
        configMapMounts = DegradeConfigMapMounts(configMapMounts, provider, degradations);
        var health = DegradeHealth(workload.Health, provider, degradations);
        unsupportedPodPatch = DegradePodPatch(unsupportedPodPatch, provider, degradations);
        var replicas = workload.Kind == WorkloadKind.Service
            ? ResolveReplicas(resolvedParameters, provider, volumes, privileges, network, unsupportedPodPatch, degradations)
            : 1;

        var resourceName = namer.ObjectName(subject);
        var secretName = namer.SecretName(subject);

        var draft = new WorkloadDesiredSpec
        {
            GroupInstanceId = pluginInstanceId,
            GroupId = pluginTypeId,
            WorkloadId = workload.Id,
            InstanceId = instanceId,
            Inst8 = inst8,
            Provider = provider.Id,
            ResourceName = resourceName,
            SecretName = secretName,
            Labels = new Dictionary<string, string>(),
            Image = image,
            Platforms = workload.Image.Platforms,
            Kind = kind,
            Replicas = replicas,
            NodeSelector = nodeSelector,
            Resources = resources,
            Network = network,
            Privileges = privileges,
            UserNamespace = userNamespace,
            Degradations = degradations,
            AppArmorProfile = appArmorProfile,
            ReadOnlyRootFilesystem = WorkloadParameterResolver.IsReadOnlyRootFilesystem(resolvedParameters),
            Volumes = volumes,
            ConfigMapMounts = configMapMounts,
            ScratchMounts = scratchMounts,
            Health = health,
            Observability = workload.Observability,
            Env = env,
            HostRequirements = workload.HostRequirements,
            UnsupportedPodPatch = unsupportedPodPatch,
            RestartNonce = bootstrap.RestartNonce,
            SecretMaterial = secretMaterial,
            ProvisionedCredentials = bootstrap.ProvisionedCredentials,
            SpecHash = string.Empty,
        };

        var specHash = SpecHasher.Compute(draft, parameterReferencesForHash);

        var finalEnv = env
            .Select(e => e.Kind == ResolvedEnvKind.SpecHash ? e with { Value = specHash } : e)
            .ToList();

        var labels = namer.Labels(new WorkloadLabelSubject
        {
            InstanceId = instanceId,
            InstallationId = installationId,
            SpecHash = specHash,
            Criticality = DominantCriticality(volumes),
            WorkloadId = workload.Id,
            ModuleId = pluginTypeId,
        });

        return draft with
        {
            Env = finalEnv,
            Labels = labels,
            SpecHash = specHash,
        };
    }


    internal static WorkloadDesiredSpec WithSpecHash(
        WorkloadDesiredSpec spec, string specHash, IWorkloadResourceNamer namer, string installationId)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(specHash);
        ArgumentNullException.ThrowIfNull(namer);

        return spec with
        {
            Env = spec.Env
                .Select(e => e.Kind == ResolvedEnvKind.SpecHash ? e with { Value = specHash } : e)
                .ToList(),
            Labels = namer.Labels(new WorkloadLabelSubject
            {
                InstanceId = spec.InstanceId,
                InstallationId = installationId,
                SpecHash = specHash,
                Criticality = DominantCriticality(spec.Volumes),
                WorkloadId = spec.WorkloadId,
                ModuleId = spec.GroupId,
            }),
            SpecHash = specHash,
        };
    }

    /// <summary>Resolves a product-image component slug to its concrete pull reference outside the workload render.
    /// Fail-CLOSED: a component with no configured entry throws. Delegates to <see cref="ResolveImage"/>.</summary>
    public static string ResolveComponentImage(string component, WorkloadOrchestratorSettings settings, ProductImageOptions? productImages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(component);
        ArgumentNullException.ThrowIfNull(settings);
        return ResolveImage(new WorkloadImage { Component = component }, settings, productImages);
    }

    private static string ResolveImage(WorkloadImage image, WorkloadOrchestratorSettings settings, ProductImageOptions? productImages)
    {
        if (!string.IsNullOrEmpty(image.Component))
            return ResolveProductImage(image.Component, settings, productImages);

        var rewrittenRef = RegistryMirrorRewriter.Rewrite(image.Ref, image.Digest, settings.Mirrors);
        return string.IsNullOrEmpty(image.Digest) ? rewrittenRef : $"{rewrittenRef}@{image.Digest}";
    }

    private static string ResolveProductImage(string component, WorkloadOrchestratorSettings settings, ProductImageOptions? productImages)
    {
        var entry = productImages?.Get(component);
        if (entry is null)
        {
            throw new WorkloadImageResolutionException(
                $"image.component '{component}' has no matching product-image configuration entry " +
                $"('{ProductImageOptions.SectionName}') — a component is resolvable only for a bundled/system product " +
                "workload with a configured product image (fail-closed).",
                WorkloadImageResolutionFailure.NoProductImageConfig);
        }

        if (string.IsNullOrWhiteSpace(entry.Ref))
        {
            throw new WorkloadImageResolutionException(
                $"product-image entry for component '{component}' has no 'ref' (registry/repository) configured.",
                WorkloadImageResolutionFailure.MissingRef);
        }

        var digest = string.IsNullOrWhiteSpace(entry.Digest) ? null : entry.Digest.Trim();
        var rewritten = RegistryMirrorRewriter.Rewrite(entry.Ref.Trim(), digest ?? string.Empty, settings.Mirrors);

        if (digest is not null)
        {
            return $"{rewritten}@{digest}";
        }

        var tag = string.IsNullOrWhiteSpace(entry.Tag) ? null : entry.Tag.Trim();
        return tag is null ? rewritten : $"{rewritten}:{tag}";
    }


    private static ResolvedResources? ResolveResources(
        WorkloadResources? declared, IReadOnlyDictionary<string, string?> resolved)
    {
        string? Pick(string overrideName, string? declaredValue)
            => resolved.TryGetValue(overrideName, out var v) && !string.IsNullOrWhiteSpace(v) ? v : declaredValue;

        var reqCpu = Pick("resources.requests.cpu", declared?.Requests?.Cpu);
        var reqMem = Pick("resources.requests.memory", declared?.Requests?.Memory);
        var limCpu = Pick("resources.limits.cpu", declared?.Limits?.Cpu);
        var limMem = Pick("resources.limits.memory", declared?.Limits?.Memory);

        if (reqCpu is null && reqMem is null && limCpu is null && limMem is null)
            return null;

        return new ResolvedResources
        {
            RequestsCpu = reqCpu,
            RequestsMemory = reqMem,
            LimitsCpu = limCpu,
            LimitsMemory = limMem,
        };
    }

    private static ResolvedNetwork? ResolveNetwork(
        WorkloadNetwork? net, IReadOnlyDictionary<string, string?> resolved, WorkloadProviderDescriptor provider,
        List<WorkloadFeatureDegradation> degradations)
    {
        if (net is null)
            return null;

        var publishesHostPorts = provider.Offers(WorkloadFeature.HostPort);
        var externalService = WorkloadParameterResolver.ExternalService(resolved);
        var publishesExternalOnHost = string.Equals(externalService, WorkloadParameterResolver.ExternalServiceHost, StringComparison.Ordinal);
        var unpublished = new List<string>();
        var ports = new List<ResolvedPort>();
        foreach (var p in net.Ports)
        {
            var requested = RequestedHostPort(p, resolved, publishesExternalOnHost);
            int? hostPort = null;
            if (requested is { } number && publishesHostPorts)
                hostPort = number;
            else if (requested is { } skipped)
                unpublished.Add($"{p.Name} on {skipped}");
            ports.Add(new ResolvedPort { Name = p.Name, Port = p.Port, Protocol = p.Protocol, HostPort = hostPort, External = p.External });
        }

        if (unpublished.Count > 0)
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.HostPort, provider,
                $"The operator asked to publish port {string.Join(", ", unpublished)} on the host",
                "the port is reachable only the way the provider exposes the workload"));
        }

        var mode = WorkloadNetworkResolution.ResolveMode(net, resolved);

        var attachments = WorkloadNetworkResolution.AppliedAttachments(net, resolved);

        if (mode != WorkloadNetworkMode.OperatorNetwork
            && WorkloadNetworkResolution.FilledSlotParameters(net, resolved) is { Count: > 0 } unattached)
        {
            degradations.Add(WorkloadFeatureDegradations.AttachmentNotApplied(AttachmentNotAppliedMessage(unattached, mode)));
        }

        return new ResolvedNetwork
        {
            HostNetwork = mode == WorkloadNetworkMode.HostNetwork,
            Mode = mode,
            Attachments = attachments,
            Mdns = net.Mdns,
            Ipv6Required = net.Ipv6Required,
            Ports = ports,
            External = ResolveExternalService(externalService, ports, resolved, provider, degradations),
        };
    }

    private static string AttachmentNotAppliedMessage(IReadOnlyList<string> slotParameters, WorkloadNetworkMode mode)
    {
        var slots = string.Join(", ", slotParameters.Select(p => $"'{p}'"));
        return $"{slots} {(slotParameters.Count == 1 ? "holds a network" : "hold networks")}, but the network mode is "
            + $"'{WorkloadNetworkAttachmentGrammar.ToWire(mode)}', so it is not attached. Set "
            + $"'{WorkloadNetworkAttachmentGrammar.NetworkModeParameter}' to "
            + $"'{WorkloadNetworkAttachmentGrammar.OperatorNetworkMode}' to attach it.";
    }

    private static int? RequestedHostPort(WorkloadPort port, IReadOnlyDictionary<string, string?> resolved, bool publishesExternalOnHost)
    {
        if (!string.IsNullOrEmpty(port.Name)
            && resolved.TryGetValue($"port.{port.Name}.hostPort", out var raw)
            && int.TryParse(raw, out var explicitPort))
        {
            return explicitPort;
        }

        return port.External && publishesExternalOnHost ? port.Port : null;
    }

    private static ResolvedExternalService? ResolveExternalService(
        string externalService, List<ResolvedPort> ports, IReadOnlyDictionary<string, string?> resolved,
        WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        var type = externalService switch
        {
            WorkloadParameterResolver.ExternalServiceNodePort => "NodePort",
            WorkloadParameterResolver.ExternalServiceLoadBalancer => "LoadBalancer",
            _ => null,
        };
        var external = ports.Where(port => port.External).Select(port => port.Name).ToList();
        if (type is null || external.Count == 0)
            return null;

        if (!provider.Offers(WorkloadFeature.ExternalService))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.ExternalService, provider,
                $"The operator asked to publish port {string.Join(", ", external)} through a {type} Service",
                "the port is reachable only the way the provider exposes the workload"));
            return null;
        }

        return new ResolvedExternalService
        {
            Type = type,
            LoadBalancerIp = externalService == WorkloadParameterResolver.ExternalServiceLoadBalancer
                ? TrimmedValue(resolved, WorkloadParameterResolver.LoadBalancerIpParameterName)
                : null,
            ExternalTrafficPolicy = TrimmedValue(resolved, WorkloadParameterResolver.ExternalTrafficPolicyParameterName),
            Annotations = WorkloadParameterResolver.ServiceAnnotations(
                TrimmedValue(resolved, WorkloadParameterResolver.ServiceAnnotationsParameterName)),
        };
    }

    private static string? TrimmedValue(IReadOnlyDictionary<string, string?> resolved, string name)
        => resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;

    private static bool ResolveUserNamespace(
        IReadOnlyDictionary<string, string?> resolved, WorkloadProviderDescriptor provider, ResolvedNetwork? network,
        ResolvedPrivileges? privileges, List<WorkloadFeatureDegradation> degradations)
    {
        if (!WorkloadParameterResolver.IsUserNamespaceRequested(resolved))
            return false;

        if (!provider.Offers(WorkloadFeature.UserNamespace))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.UserNamespace, provider,
                "security.userNamespace is on", "the workload runs without a user namespace"));
            return false;
        }

        if (network?.HostNetwork == true)
        {
            degradations.Add(WorkloadFeatureDegradations.UserNamespaceSkippedForHostNetwork());
            return false;
        }

        if (WorkloadDevicePassthrough.NeedsPrivileged(provider, privileges?.DevicePaths.Count ?? 0))
        {
            degradations.Add(WorkloadFeatureDegradations.UserNamespaceSkippedForDevicePassthrough());
            return false;
        }

        return true;
    }

    private static string? ResolveAppArmorProfile(
        IReadOnlyDictionary<string, string?> resolved, WorkloadProviderDescriptor provider,
        List<WorkloadFeatureDegradation> degradations)
    {
        if (WorkloadParameterResolver.AppArmorProfile(resolved) is not { } profile)
            return null;

        if (provider.Offers(WorkloadFeature.AppArmor))
            return profile;

        degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.AppArmor, provider,
            $"security.appArmorProfile asks for the node profile '{profile}'", "the container runs under the runtime's default profile"));
        return null;
    }

    private static WorkloadKind DegradeKind(
        WorkloadKind kind, WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (kind == WorkloadKind.PerNode && !provider.Offers(WorkloadFeature.PerNode))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.PerNode, provider,
                "This workload is per-node, one replica on every matching node", "it runs as one instance"));
            return WorkloadKind.Service;
        }

        if (kind == WorkloadKind.ScanPerNode && !provider.Offers(WorkloadFeature.ScanPerNode))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.ScanPerNode, provider,
                "This workload is scan-per-node, a run-once job on every matching node", "the scan is skipped"));
        }

        return kind;
    }

    private static void DegradePlacement(
        ResolvedResources? resources, SortedDictionary<string, string> nodeSelector, IReadOnlyList<ResolvedVolume> volumes,
        WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (resources?.RequestsCpu is { } cpuRequest && !provider.Offers(WorkloadFeature.CpuRequest))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.CpuRequest, provider,
                $"The workload requests {cpuRequest} CPU", "only the CPU limit applies"));
        }

        if (nodeSelector.Count > 0 && !provider.Offers(WorkloadFeature.NodeSelector))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.NodeSelector, provider,
                $"The workload selects nodes by {string.Join(", ", nodeSelector.Select(pair => $"{pair.Key}={pair.Value}"))}",
                "it runs on the provider's one host, and the selector is ignored"));
        }

        var sized = volumes.Where(volume => !volume.ExistingClaim).ToList();
        if (sized.Count > 0 && !provider.Offers(WorkloadFeature.SizedVolumes))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.SizedVolumes, provider,
                $"The workload sizes its volumes ({string.Join(", ", sized.Select(volume => $"{volume.Id} {volume.Size}"))})",
                "the volumes have no size limit"));
        }
    }

    private static void DegradeDiskScratch(
        IReadOnlyList<ResolvedScratchMount> scratchMounts, WorkloadProviderDescriptor provider,
        List<WorkloadFeatureDegradation> degradations)
    {
        var disk = scratchMounts.Where(mount => mount.Medium == ScratchMedium.Disk).ToList();
        if (disk.Count > 0 && !provider.Offers(WorkloadFeature.DiskScratch))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.DiskScratch, provider,
                $"The workload bounds disk scratch directories ({string.Join(", ", disk.Select(mount => $"{mount.MountPath} {mount.Size}"))})",
                "the directories are volumes with no size bound, removed with the container"));
        }
    }

    private static int ResolveReplicas(
        IReadOnlyDictionary<string, string?> resolvedParameters, WorkloadProviderDescriptor provider,
        List<ResolvedVolume> volumes, ResolvedPrivileges? privileges, ResolvedNetwork? network,
        UnsupportedPodPatchSpec? podPatch, List<WorkloadFeatureDegradation> degradations)
    {
        var requested = WorkloadParameterResolver.RequestedReplicas(resolvedParameters);
        if (requested is null or 1)
            return 1;

        var asked = $"{WorkloadParameterResolver.ReplicasParameterName} asks for {requested} replicas";
        if (requested == 0)
        {
            degradations.Add(WorkloadFeatureDegradations.Replicas(WorkloadDegradationReason.InvalidValue,
                $"The stored {WorkloadParameterResolver.ReplicasParameterName} value '{resolvedParameters[WorkloadParameterResolver.ReplicasParameterName]}' "
                + $"is not a whole number from 1 to {WorkloadParameterResolver.MaxReplicas}, so the data is invalid; the workload runs one replica."));
            return 1;
        }

        if (!provider.Offers(WorkloadFeature.Replicas))
        {
            degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.Replicas, provider, asked,
                "the workload runs one replica"));
            return 1;
        }

        if (volumes.Count > 0)
        {
            degradations.Add(WorkloadFeatureDegradations.Replicas(WorkloadDegradationReason.PersistentVolume,
                $"{asked}, but the workload mounts a persistent volume that only one pod may write; it runs one replica."));
            return 1;
        }

        if (privileges is { DevicePaths.Count: > 0 })
        {
            degradations.Add(WorkloadFeatureDegradations.Replicas(WorkloadDegradationReason.DevicePassthrough,
                $"{asked}, but the workload binds a host device, which belongs to one pod; it runs one replica."));
            return 1;
        }

        if (network is { HostNetwork: true })
        {
            degradations.Add(WorkloadFeatureDegradations.Replicas(WorkloadDegradationReason.HostNetwork,
                $"{asked}, but the workload runs on the host network, where a second pod on the node would need the same "
                + "ports; it runs one replica."));
            return 1;
        }

        if (podPatch is not null && PatchRewritesReplicaRollout(podPatch.PatchJson))
        {
            degradations.Add(WorkloadFeatureDegradations.Replicas(WorkloadDegradationReason.PodPatch,
                $"{asked}, but the workload's unsupportedPodPatch rewrites the replica count, the rollout strategy or the "
                + "annotations a multi-replica Deployment carries; it runs one replica."));
            return 1;
        }

        return requested.Value;
    }

    private static readonly string[] ReplicaRolloutPointers =
    [
        "/spec/replicas",
        "/spec/strategy",
        "/metadata/annotations/reeve-iot.dev~1replicas",
    ];

    private static bool PatchRewritesReplicaRollout(string patchJson)
    {
        using var document = JsonDocument.Parse(patchJson);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return true;

        foreach (var operation in document.RootElement.EnumerateArray())
        {
            foreach (var member in new[] { "path", "from" })
            {
                if (operation.ValueKind == JsonValueKind.Object
                    && operation.TryGetProperty(member, out var pointer)
                    && pointer.ValueKind == JsonValueKind.String
                    && ReplicaRolloutPointers.Any(target => Overlaps(pointer.GetString()!, target)))
                    return true;
            }
        }

        return false;
    }

    private static bool Overlaps(string pointer, string target)
        => string.Equals(pointer, target, StringComparison.Ordinal)
           || target.StartsWith(pointer + "/", StringComparison.Ordinal)
           || pointer.StartsWith(target + "/", StringComparison.Ordinal);

    private static List<ResolvedConfigMapMount> DegradeConfigMapMounts(
        List<ResolvedConfigMapMount> mounts, WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (mounts.Count == 0 || provider.Offers(WorkloadFeature.ConfigMapMounts))
            return mounts;

        degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.ConfigMapMounts, provider,
            $"The operator mounts ConfigMap {string.Join(", ", mounts.Select(mount => $"'{mount.ConfigMapName}' at {mount.MountPath}"))}",
            "the mounts are skipped"));
        return [];
    }

    private static WorkloadHealth DegradeHealth(
        WorkloadHealth health, WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (health.Mode != WorkloadHealthMode.Http || provider.Offers(WorkloadFeature.HttpHealth))
            return health;

        degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.HttpHealth, provider,
            "The workload's health is checked over http", "its health follows the container's state"));
        return new WorkloadHealth { Mode = WorkloadHealthMode.Container };
    }

    private static UnsupportedPodPatchSpec? DegradePodPatch(
        UnsupportedPodPatchSpec? patch, WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (patch is null || provider.Offers(WorkloadFeature.PodPatch))
            return patch;

        degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.PodPatch, provider,
            "The workload declares an unsupportedPodPatch", "the patch is skipped"));
        return null;
    }

    /// <summary>Every name that can carry placement, in read order: the manifest's own NodeSelector parameters
    /// (sorted), then the reserved operator name last so an operator's placement wins a key the author also set.</summary>
    public static IReadOnlyList<string> NodeSelectorParameterNames(WorkloadManifest workload)
    {
        ArgumentNullException.ThrowIfNull(workload);

        var declared = workload.Parameters
            .Where(p => p.Type == WorkloadParameterType.NodeSelector && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => p.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        if (!declared.Contains(WorkloadParameterResolver.NodeSelectorParameterName, StringComparer.Ordinal))
            declared.Add(WorkloadParameterResolver.NodeSelectorParameterName);

        return declared;
    }

    private static SortedDictionary<string, string> ResolveNodeSelector(
        WorkloadManifest workload, IReadOnlyDictionary<string, string?> resolved)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var name in NodeSelectorParameterNames(workload))
        {
            if (!resolved.TryGetValue(name, out var raw))
                continue;

            foreach (var (key, value) in WorkloadNodeSelectorGrammar.Parse(raw))
                map[key] = value;
        }

        return map;
    }

    private static ResolvedPrivileges? ResolvePrivileges(
        WorkloadManifest workload, WorkloadProviderDescriptor provider, string pluginTypeId,
        IReadOnlyDictionary<string, string?> resolved)
    {
        var identity = WorkloadRunAs.Resolve(workload, name => resolved.GetValueOrDefault(name));
        var priv = workload.Privileges;
        if (priv is null)
        {
            return identity.IsEmpty
                ? null
                : new ResolvedPrivileges { RunAsUser = identity.User, RunAsGroup = identity.Group, FsGroup = identity.FsGroup };
        }

        var caps = priv.Capabilities.Select(CapabilityWire).ToList();
        var dbusPath = priv.HostDbus ? ResolveDbusHostPath(resolved) : null;
        var devices = ResolveDevices(priv, resolved);
        var hostPaths = ResolveHostPaths(priv, resolved);
        var nls = ResolveNodeLocalStateWithoutSubdir(priv, workload, provider, pluginTypeId);

        return new ResolvedPrivileges
        {
            Capabilities = caps,
            Privileged = priv.Privileged,
            DevicePassthroughPrivileged = !priv.Privileged
                && WorkloadDevicePassthrough.NeedsPrivileged(provider, devices.Paths.Distinct().Count()),
            RunAsUser = identity.User,
            RunAsGroup = identity.Group,
            FsGroup = identity.FsGroup,
            TunDevice = priv.TunDevice,
            CallsBackendRest = priv.CallsBackendRest,
            DbusHostPath = dbusPath,
            DevicePaths = devices.Paths.Distinct().ToList(),
            DeviceGroupIds = devices.GroupIds.ToList(),
            JoinsDeviceGroups = devices.JoinsDeviceGroups,
            DeviceResources = ResolveDeviceResources(priv, resolved),
            HostPaths = hostPaths,
            NodeLocalState = nls,
        };
    }

    private static List<string> ResolveDeviceResources(WorkloadPrivileges priv, IReadOnlyDictionary<string, string?> resolved)
        => priv.DeviceResources
            .Select(slot => string.IsNullOrEmpty(slot.Parameter) ? null : TrimmedValue(resolved, slot.Parameter))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static ResolvedPrivileges? DegradeDeviceResources(
        ResolvedPrivileges? privileges, WorkloadProviderDescriptor provider, List<WorkloadFeatureDegradation> degradations)
    {
        if (privileges is null || privileges.DeviceResources.Count == 0 || provider.Offers(WorkloadFeature.DeviceResource))
            return privileges;

        degradations.Add(WorkloadFeatureDegradations.Unsupported(WorkloadFeature.DeviceResource, provider,
            $"The operator asked for the device plugin resource {string.Join(", ", privileges.DeviceResources)}",
            "no device is granted"));
        return privileges with { DeviceResources = [] };
    }

    private static string ResolveDbusHostPath(IReadOnlyDictionary<string, string?> resolved)
        => resolved.TryGetValue(WorkloadPrivilegeRequirements.DbusHostPathParameter, out var v) && !string.IsNullOrWhiteSpace(v)
            ? v.Trim()
            : WorkloadPrivilegeRequirements.DefaultDbusHostPath;

    private sealed record ResolvedDevices(List<string> Paths, SortedSet<int> GroupIds, bool JoinsDeviceGroups);

    private static ResolvedDevices ResolveDevices(WorkloadPrivileges priv, IReadOnlyDictionary<string, string?> resolved)
    {
        var devicePaths = new List<string>();
        var deviceGroupIds = new SortedSet<int>();
        var joinsDeviceGroups = false;
        foreach (var device in priv.Devices)
        {
            if (string.IsNullOrEmpty(device.Parameter))
                continue;

            foreach (var key in DeviceKeys(device))
            {
                if (!resolved.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
                    continue;

                devicePaths.Add(value.Trim());

                if (device.Group != WorkloadDeviceGroup.Auto)
                    continue;

                joinsDeviceGroups = true;

                if (TryResolveDeviceGroupId(resolved, key, out var gid))
                    deviceGroupIds.Add(gid);
            }
        }

        return new ResolvedDevices(devicePaths, deviceGroupIds, joinsDeviceGroups);
    }

    private static IEnumerable<string> DeviceKeys(WorkloadDevice device)
        => device.MaxCount > 1
            ? Enumerable.Range(0, device.MaxCount).Select(i => WorkloadParameterResolver.DeviceIndexKey(device.Parameter, i))
            : new[] { device.Parameter };

    private static bool TryResolveDeviceGroupId(IReadOnlyDictionary<string, string?> resolved, string deviceKey, out int gid)
    {
        gid = 0;
        return resolved.TryGetValue(WorkloadParameterResolver.DeviceGroupIdKey(deviceKey), out var gidRaw)
            && int.TryParse(gidRaw, out gid) && gid > 0;
    }

    private static List<ResolvedHostPath> ResolveHostPaths(WorkloadPrivileges priv, IReadOnlyDictionary<string, string?> resolved)
    {
        var hostPaths = new List<ResolvedHostPath>();
        foreach (var hp in priv.HostPaths)
        {
            if (!string.IsNullOrEmpty(hp.Parameter)
                && !string.IsNullOrEmpty(hp.MountPath)
                && resolved.TryGetValue(hp.Parameter, out var hpValue)
                && !string.IsNullOrWhiteSpace(hpValue))
            {
                hostPaths.Add(new ResolvedHostPath { HostPath = hpValue.Trim(), MountPath = hp.MountPath });
            }
        }

        return hostPaths;
    }

    private static ResolvedNodeLocalState? ResolveNodeLocalStateWithoutSubdir(
        WorkloadPrivileges priv, WorkloadManifest workload, WorkloadProviderDescriptor provider, string pluginTypeId)
    {
        if (priv.NodeLocalState is not { } declared)
            return null;

        var root = provider.NodeStateRoot;
        var hostPath = $"{TrimTrailingSlash(root)}/{pluginTypeId}/{workload.Id}";
        return new ResolvedNodeLocalState { HostPath = hostPath, Criticality = declared.Criticality };
    }

    private static List<ResolvedVolume> ResolveVolumes(
        WorkloadManifest workload, IWorkloadResourceNamer namer,
        WorkloadNamingSubject subject,
        IReadOnlyDictionary<string, string?> resolvedParameters)
    {
        var list = new List<ResolvedVolume>();
        foreach (var v in workload.Volumes)
        {
            var adopted = resolvedParameters.TryGetValue($"existingClaim.{v.Id}", out var claim)
                          && !string.IsNullOrWhiteSpace(claim);
            var resourceName = adopted
                ? claim!.Trim()
                : namer.VolumeName(subject, v.Id);

            var size = resolvedParameters.TryGetValue($"{VolumeSizeOverrideParameterPrefix}{v.Id}", out var sizeOverride)
                       && !string.IsNullOrWhiteSpace(sizeOverride)
                ? MaxStorageSize(sizeOverride.Trim(), v.Size)
                : v.Size;

            list.Add(new ResolvedVolume
            {
                Id = v.Id,
                MountPath = v.MountPath,
                Size = size,
                Criticality = v.Criticality,
                AccessMode = v.AccessMode,
                ResourceName = resourceName,
                ExistingClaim = adopted,
            });
        }
        return list;
    }

    private static string MaxStorageSize(string @override, string declared)
    {
        var overrideOk = StorageQuantity.TryParseBytes(@override, out var overrideBytes);
        var declaredOk = StorageQuantity.TryParseBytes(declared, out var declaredBytes);

        if (overrideOk && declaredOk)
        {
            return overrideBytes >= declaredBytes ? @override : declared;
        }

        return declaredOk ? declared : @override;
    }

    private static List<ResolvedScratchMount> ResolveScratchMounts(WorkloadManifest workload)
        => workload.Scratch
            .Select(m => new ResolvedScratchMount
            {
                MountPath = m.MountPath,
                Size = m.Size,
                Medium = m.Medium,
                SizeBytes = StorageQuantity.TryParseBytes(m.Size, out var bytes) && bytes > 0
                    ? bytes
                    : throw new InvalidOperationException(
                        $"scratch '{m.MountPath}' has size '{m.Size}', which the manifest parser refuses; the manifest was not parsed by it."),
            })
            .ToList();

    private static List<ResolvedConfigMapMount> ResolveConfigMapMounts(
        WorkloadManifest workload, IReadOnlyDictionary<string, string?> resolved)
    {
        var list = new List<ResolvedConfigMapMount>();
        foreach (var cm in workload.ConfigMapMounts)
        {
            if (resolved.TryGetValue(cm.Parameter, out var v) && !string.IsNullOrWhiteSpace(v))
                list.Add(new ResolvedConfigMapMount { MountPath = cm.MountPath, ConfigMapName = v.Trim() });
        }
        return list;
    }

    private static bool IsPasswordParameter(WorkloadManifest workload, string parameterName)
        => workload.Parameters.Any(p =>
            p.Type == WorkloadParameterType.Password
            && string.Equals(p.Name, parameterName, StringComparison.Ordinal));

    private static List<ResolvedEnvVar> ResolveEnv(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> resolved,
        WorkloadBootstrapContext bootstrap,
        out IReadOnlyDictionary<string, string> secretMaterial)
    {
        var env = new List<ResolvedEnvVar>();
        var material = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var e in workload.Env)
        {
            if (string.IsNullOrEmpty(e.Name) || string.IsNullOrEmpty(e.From))
                continue;

            if (e.From.StartsWith("parameter:", StringComparison.Ordinal))
            {
                AddParameterEnv(workload, resolved, e, env, material);
            }
            else if (e.From.StartsWith("literal:", StringComparison.Ordinal))
            {
                env.Add(new ResolvedEnvVar { Name = e.Name, Kind = ResolvedEnvKind.Literal, Value = e.From["literal:".Length..] });
            }
            else if (e.From.StartsWith("bootstrap:", StringComparison.Ordinal))
            {
                AddBootstrapEnv(bootstrap, e, env, material);
            }
        }

        EnsureSpecHashEnv(env);
        ApplyHostEnv(env, material, bootstrap.HostEnv);
        ApplyAppVersionEnv(env, bootstrap.AppVersion);

        secretMaterial = material;
        return env;
    }

    private static void AddParameterEnv(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> resolved,
        WorkloadEnv e,
        List<ResolvedEnvVar> env,
        Dictionary<string, string> material)
    {
        var name = e.From["parameter:".Length..];
        resolved.TryGetValue(name, out var value);
        if (string.IsNullOrWhiteSpace(value))
            return;

        if (IsPasswordParameter(workload, name))
        {
            env.Add(new ResolvedEnvVar { Name = e.Name, Kind = ResolvedEnvKind.SecretRef });
            material[e.Name] = value;
        }
        else
        {
            env.Add(new ResolvedEnvVar { Name = e.Name, Kind = ResolvedEnvKind.Literal, Value = value });
        }
    }

    private static void AddBootstrapEnv(
        WorkloadBootstrapContext bootstrap,
        WorkloadEnv e,
        List<ResolvedEnvVar> env,
        Dictionary<string, string> material)
    {
        var key = e.From["bootstrap:".Length..];
        var value = bootstrap.Values.TryGetValue(key, out var resolvedValue)
            ? resolvedValue
            : BootstrapValue.Literal(null);

        if (value.CredentialId is { } credentialId)
        {
            env.Add(new ResolvedEnvVar
            {
                Name = e.Name,
                Kind = ResolvedEnvKind.SecretRef,
                SecretRef = string.IsNullOrEmpty(bootstrap.SecretName) ? null : bootstrap.SecretName,
                CredentialId = credentialId,
            });
            return;
        }

        if (value.Kind == ResolvedEnvKind.SecretRef
            && string.IsNullOrEmpty(value.SecretRefName)
            && string.IsNullOrEmpty(value.SecretMaterial))
        {
            return;
        }

        env.Add(value.Kind switch
        {
            ResolvedEnvKind.SecretRef => new ResolvedEnvVar { Name = e.Name, Kind = ResolvedEnvKind.SecretRef, SecretRef = value.SecretRefName },
            ResolvedEnvKind.SpecHash => new ResolvedEnvVar { Name = e.Name, Kind = ResolvedEnvKind.SpecHash },
            _ => new ResolvedEnvVar
            {
                Name = e.Name,
                Kind = ResolvedEnvKind.Literal,
                Value = value.Value,
                ExcludedFromSpecHash = value.ExcludedFromSpecHash,
            },
        });

        if (value.SecretMaterial is { Length: > 0 } secretMaterialValue)
        {
            material[e.Name] = secretMaterialValue;
        }
    }

    private static void EnsureSpecHashEnv(List<ResolvedEnvVar> env)
    {
        var hasSpecHashEnv = false;
        for (var i = 0; i < env.Count; i++)
        {
            if (!string.Equals(env[i].Name, SpecHashEnv, StringComparison.Ordinal))
                continue;

            hasSpecHashEnv = true;
            env[i] = new ResolvedEnvVar { Name = SpecHashEnv, Kind = ResolvedEnvKind.SpecHash };
        }

        if (!hasSpecHashEnv)
        {
            env.Add(new ResolvedEnvVar { Name = SpecHashEnv, Kind = ResolvedEnvKind.SpecHash });
        }
    }

    private static void ApplyHostEnv(
        List<ResolvedEnvVar> env, Dictionary<string, string> material, IReadOnlyList<ResolvedEnvVar> hostEnv)
    {
        foreach (var forced in hostEnv)
        {
            var replaced = false;
            for (var i = 0; i < env.Count; i++)
            {
                if (!string.Equals(env[i].Name, forced.Name, StringComparison.Ordinal))
                    continue;

                env[i] = forced;
                replaced = true;
            }

            if (replaced)
            {
                material.Remove(forced.Name);
            }
            else
            {
                env.Add(forced);
            }
        }
    }

    private static void ApplyAppVersionEnv(List<ResolvedEnvVar> env, string? bootstrapAppVersion)
    {
        var appVersion = string.IsNullOrWhiteSpace(bootstrapAppVersion) ? null : bootstrapAppVersion.Trim();
        var hasAppVersionEnv = false;
        for (var i = 0; i < env.Count; i++)
        {
            if (!string.Equals(env[i].Name, AppVersionEnv, StringComparison.Ordinal))
                continue;

            hasAppVersionEnv = true;
            if (appVersion is not null)
                env[i] = new ResolvedEnvVar { Name = AppVersionEnv, Kind = ResolvedEnvKind.Literal, Value = appVersion };
        }

        if (!hasAppVersionEnv && appVersion is not null)
        {
            env.Add(new ResolvedEnvVar { Name = AppVersionEnv, Kind = ResolvedEnvKind.Literal, Value = appVersion });
        }
    }

    private static string? DominantCriticality(IReadOnlyList<ResolvedVolume> volumes)
    {
        if (volumes.Count == 0)
            return null;
        var worst = volumes.Max(v => v.Criticality);
        return worst switch
        {
            VolumeCriticality.Cache => "cache",
            VolumeCriticality.Recoverable => "recoverable",
            VolumeCriticality.Critical => "critical",
            _ => null,
        };
    }

    private static string TrimTrailingSlash(string s) => s.Length > 1 ? s.TrimEnd('/') : s;

    private static string CapabilityWire(WorkloadCapability capability) => WorkloadCapabilityNames.Wire(capability);
}
