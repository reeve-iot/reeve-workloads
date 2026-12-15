using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.Network;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>The one producer of the reserved parameter names a workload synthesizes, with each name's fixed type. The
/// parser reserves them for every provider, so a manifest cannot declare one with another type. A name whose feature
/// the provider does not offer is still accepted and stored: the spec factory falls back from it and reports so. Device
/// index and group-id keys are reserved by their '[' and ':' instead.</summary>
internal static class WorkloadReservedParameters
{
    /// <summary>The reserved names of <paramref name="workload"/> and their types, in synthesis order.</summary>
    internal static IReadOnlyList<KeyValuePair<string, WorkloadParameterType>> For(WorkloadManifest workload)
    {
        ArgumentNullException.ThrowIfNull(workload);
        var names = new List<KeyValuePair<string, WorkloadParameterType>>();

        void Add(string name, WorkloadParameterType type) => names.Add(new(name, type));

        if (workload.Privileges?.HostDbus == true)
            Add(WorkloadPrivilegeRequirements.DbusHostPathParameter, WorkloadParameterType.Text);

        foreach (var name in WorkloadParameterResolver.ResourceOverrideParameterNames)
            Add(name, WorkloadParameterType.Text);

        Add(WorkloadParameterResolver.NodeSelectorParameterName, WorkloadParameterType.NodeSelector);

        Add(WorkloadParameterResolver.UserNamespaceParameterName, WorkloadParameterType.Boolean);

        Add(WorkloadParameterResolver.AppArmorProfileParameterName, WorkloadParameterType.Text);

        foreach (var name in WorkloadRunAs.ParameterNames)
            Add(name, WorkloadParameterType.Integer);

        Add(WorkloadParameterResolver.ReadOnlyRootFilesystemParameterName, WorkloadParameterType.Boolean);

        if (workload.Kind == WorkloadKind.Service)
            Add(WorkloadParameterResolver.ReplicasParameterName, WorkloadParameterType.Integer);

        if (workload.Network is { } network)
            AddNetworkNames(names, network);

        AddVolumeNames(names, workload);

        return names;
    }

    /// <summary>The feature a reserved name feeds, for the names only some providers apply; null for the rest.</summary>
    internal static WorkloadFeature? FeatureOf(string name)
        => IsHostPortParameter(name) ? WorkloadFeature.HostPort
            : ExternalServiceDetailNames.Contains(name) ? WorkloadFeature.ExternalService
            : string.Equals(name, WorkloadParameterResolver.UserNamespaceParameterName, StringComparison.Ordinal) ? WorkloadFeature.UserNamespace
            : string.Equals(name, WorkloadParameterResolver.AppArmorProfileParameterName, StringComparison.Ordinal) ? WorkloadFeature.AppArmor
            : string.Equals(name, WorkloadParameterResolver.ReplicasParameterName, StringComparison.Ordinal) ? WorkloadFeature.Replicas
            : null;

    /// <summary>True when <paramref name="provider"/> applies the value of the reserved <paramref name="name"/>.</summary>
    internal static bool AppliesOn(string name, WorkloadProviderDescriptor provider)
        => FeatureOf(name) is not { } feature || provider.Offers(feature);

    private static void AddNetworkNames(
        List<KeyValuePair<string, WorkloadParameterType>> names, WorkloadNetwork network)
    {
        foreach (var port in network.Ports)
        {
            if (!string.IsNullOrEmpty(port.Name))
                names.Add(new(HostPortParameter(port.Name), WorkloadParameterType.Integer));
        }

        if (network.Ports.Any(port => port.External && !string.IsNullOrEmpty(port.Name)))
        {
            names.Add(new(WorkloadParameterResolver.ExternalServiceParameterName, WorkloadParameterType.Enum));
            names.Add(new(WorkloadParameterResolver.LoadBalancerIpParameterName, WorkloadParameterType.Text));
            names.Add(new(WorkloadParameterResolver.ExternalTrafficPolicyParameterName, WorkloadParameterType.Enum));
            names.Add(new(WorkloadParameterResolver.ServiceAnnotationsParameterName, WorkloadParameterType.Text));
        }

        if (network.HostNetwork || network.Attachments.Count > 0)
        {
            names.Add(new(WorkloadNetworkAttachmentGrammar.NetworkModeParameter, WorkloadParameterType.Enum));
            names.Add(new(WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter, WorkloadParameterType.NetworkAttachment));
        }
    }

    private static void AddVolumeNames(List<KeyValuePair<string, WorkloadParameterType>> names, WorkloadManifest workload)
    {
        foreach (var volume in workload.Volumes)
        {
            if (string.IsNullOrEmpty(volume.Id))
                continue;
            names.Add(new(ExistingClaimParameter(volume.Id), WorkloadParameterType.Text));
            names.Add(new($"{WorkloadDesiredSpecFactory.VolumeSizeOverrideParameterPrefix}{volume.Id}", WorkloadParameterType.StorageSize));
        }
    }

    /// <summary>The value a reserved name resolves to when neither the author nor the operator sets it.</summary>
    internal static string? SynthesizedDefault(WorkloadManifest workload, string name)
    {
        if (string.Equals(name, WorkloadPrivilegeRequirements.DbusHostPathParameter, StringComparison.Ordinal))
            return WorkloadPrivilegeRequirements.DefaultDbusHostPath;
        if (string.Equals(name, WorkloadNetworkAttachmentGrammar.NetworkModeParameter, StringComparison.Ordinal))
            return workload.Network?.HostNetwork == true
                ? WorkloadNetworkAttachmentGrammar.HostNetworkMode
                : WorkloadNetworkAttachmentGrammar.ClusterMode;
        if (string.Equals(name, WorkloadParameterResolver.RunAsUserParameterName, StringComparison.Ordinal))
            return workload.Privileges?.RunAsRoot == true ? "0" : null;
        if (string.Equals(name, WorkloadParameterResolver.FsGroupParameterName, StringComparison.Ordinal))
            return workload.Privileges?.FsGroup?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>The reserved names a manifest may mark <c>required</c>. A required one resolves only from the
    /// operator's value: the manifest's default is the value the host offers in its form, never one applied for it.</summary>
    internal static readonly IReadOnlySet<string> OperatorRequirable = new HashSet<string>(StringComparer.Ordinal)
    {
        WorkloadParameterResolver.NodeSelectorParameterName,
        WorkloadParameterResolver.RunAsUserParameterName,
        WorkloadParameterResolver.RunAsGroupParameterName,
        WorkloadParameterResolver.FsGroupParameterName,
    };

    /// <summary>The names that only shape the external Service, applied by a provider that offers one.</summary>
    internal static readonly IReadOnlySet<string> ExternalServiceDetailNames = new HashSet<string>(StringComparer.Ordinal)
    {
        WorkloadParameterResolver.LoadBalancerIpParameterName,
        WorkloadParameterResolver.ExternalTrafficPolicyParameterName,
        WorkloadParameterResolver.ServiceAnnotationsParameterName,
    };

    /// <summary>True for the names that choose and shape how external ports are published.</summary>
    internal static bool IsExternalServiceParameter(string name)
        => string.Equals(name, WorkloadParameterResolver.ExternalServiceParameterName, StringComparison.Ordinal)
            || ExternalServiceDetailNames.Contains(name);

    internal static string HostPortParameter(string portName) => $"port.{portName}.hostPort";

    internal static string ExistingClaimParameter(string volumeId) => $"existingClaim.{volumeId}";

    internal static bool IsHostPortParameter(string name)
        => name.StartsWith("port.", StringComparison.Ordinal) && name.EndsWith(".hostPort", StringComparison.Ordinal);
}
