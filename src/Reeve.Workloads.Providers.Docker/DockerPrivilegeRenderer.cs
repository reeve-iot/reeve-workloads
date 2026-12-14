using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Docker.DotNet.Models;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

namespace Reeve.Workloads.Providers.Docker;

internal sealed class DockerPrivilegeRenderer : IDockerPrivilegeRenderer
{
    private const string DevicePermissions = "rwm";

    public DockerPrivilegeRendering RenderPrivileges(WorkloadDesiredSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var priv = spec.Privileges;

        var hostConfig = new HostConfig
        {
            CapDrop = new List<string> { "ALL" },
            SecurityOpt = new List<string> { NoNewPrivileges },
        };

        if (spec.AppArmorProfile is { } appArmorProfile)
        {
            hostConfig.SecurityOpt.Add(AppArmorSecurityOption(appArmorProfile));
        }

        if (priv is null)
        {
            return new DockerPrivilegeRendering { HostConfig = hostConfig, User = null };
        }

        if (priv.Capabilities is { Count: > 0 })
        {
            hostConfig.CapAdd = new List<string>(priv.Capabilities);
        }

        hostConfig.Privileged = priv.Privileged;

        var groups = DockerSupplementaryGroups.For(priv);
        if (groups.Count > 0)
        {
            hostConfig.GroupAdd = groups.Select(g => g.ToString(CultureInfo.InvariantCulture)).ToList();
        }

        var binds = Binds(priv);
        if (binds.Count > 0)
        {
            hostConfig.Binds = binds;
        }

        var devices = Devices(priv);
        if (devices.Count > 0)
        {
            hostConfig.Devices = devices;
        }

        return new DockerPrivilegeRendering
        {
            HostConfig = hostConfig,
            User = ContainerUser(priv),
        };
    }

    /// <summary>Always set: a setuid binary in a publisher's image must not regain what the consented profile
    /// leaves out.</summary>
    internal const string NoNewPrivileges = "no-new-privileges";

    internal static string AppArmorSecurityOption(string profile) => $"apparmor={profile}";

    /// <summary>The <c>user</c> a container runs as: the operator's <c>security.runAsUser</c>, with
    /// <c>security.runAsGroup</c> when set, or <see langword="null"/> to run as the user the image names.</summary>
    internal static string? ContainerUser(ResolvedPrivileges? priv) => priv?.RunAsUser switch
    {
        null => null,
        { } user when priv.RunAsGroup is { } group => string.Create(CultureInfo.InvariantCulture, $"{user}:{group}"),
        { } user => user.ToString(CultureInfo.InvariantCulture),
    };

    private static List<string> Binds(ResolvedPrivileges priv)
    {
        var binds = new List<string>();

        if (!string.IsNullOrEmpty(priv.DbusHostPath))
        {
            binds.Add($"{priv.DbusHostPath}:{priv.DbusHostPath}:ro");
        }

        if (priv.NodeLocalState is { } nls && !string.IsNullOrEmpty(nls.HostPath))
        {
            binds.Add($"{nls.HostPath}:{nls.HostPath}");
        }

        foreach (var hp in priv.HostPaths)
        {
            if (!string.IsNullOrEmpty(hp.HostPath) && !string.IsNullOrEmpty(hp.MountPath))
            {
                binds.Add($"{hp.HostPath}:{hp.MountPath}:ro");
            }
        }

        return binds;
    }

    private static List<DeviceMapping> Devices(ResolvedPrivileges priv)
    {
        var devices = new List<DeviceMapping>();

        if (priv.TunDevice)
        {
            devices.Add(Device("/dev/net/tun"));
        }

        foreach (var path in priv.DevicePaths)
        {
            if (!string.IsNullOrEmpty(path))
            {
                devices.Add(Device(path));
            }
        }

        return devices;
    }

    private static DeviceMapping Device(string path) => new()
    {
        PathOnHost = path,
        PathInContainer = path,
        CgroupPermissions = DevicePermissions,
    };
}
