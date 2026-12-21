using System.Text.Json.Serialization;

namespace Reeve.Workloads.Abstractions.Providers;

/// <summary>A capability a workload can ask of its provider. The catalog is closed: a feature exists only where the
/// desired spec has a field for it and the library knows what to do when a provider lacks it.</summary>
/// <remarks>A provider declares its support for each feature in <see cref="WorkloadProviderDescriptor.Features"/>. A
/// feature it does not support never blocks a deployment: the spec factory applies the feature's fallback and records a
/// <see cref="Domain.DesiredSpec.WorkloadFeatureDegradation"/> the operator can read.</remarks>
[JsonConverter(typeof(JsonStringEnumConverter<WorkloadFeature>))]
public enum WorkloadFeature
{
    /// <summary>A <c>per-node</c> workload, one replica on every matching node. Fallback: one instance on the single host.</summary>
    [JsonStringEnumMemberName("workload.perNode")]
    PerNode = 1,

    /// <summary>A <c>scan-per-node</c> workload, a run-once job on every matching node. Fallback: the scan is skipped.</summary>
    [JsonStringEnumMemberName("workload.scanPerNode")]
    ScanPerNode = 2,

    /// <summary>A CPU request distinct from the CPU limit. Fallback: only the limit applies.</summary>
    [JsonStringEnumMemberName("resources.cpuRequest")]
    CpuRequest = 3,

    /// <summary>Placement on a fleet of nodes by selector. Fallback: the selector is ignored on the single host.</summary>
    [JsonStringEnumMemberName("placement.nodeSelector")]
    NodeSelector = 4,

    /// <summary>Publishing a container port on the host through <c>port.{name}.hostPort</c>. Fallback: the port is not published.</summary>
    [JsonStringEnumMemberName("network.hostPort")]
    HostPort = 5,

    /// <summary>Attaching a workload to operator networks. Without them the instance is parked rather than moved onto
    /// another network, because an operator network is an isolation boundary.</summary>
    [JsonStringEnumMemberName("network.operatorNetworks")]
    OperatorNetworks = 6,

    /// <summary>Running a workload in its own user namespace. Fallback: it runs without one.</summary>
    [JsonStringEnumMemberName("security.userNamespace")]
    UserNamespace = 7,

    /// <summary>Running a container under a named node AppArmor profile. Fallback: the runtime's default profile.</summary>
    [JsonStringEnumMemberName("security.appArmor")]
    AppArmor = 8,

    /// <summary>Volumes provisioned at the declared size. Fallback: the volume has no size limit.</summary>
    [JsonStringEnumMemberName("storage.sizedVolumes")]
    SizedVolumes = 9,

    /// <summary>Volumes provisioned from a named storage class. Fallback: the provider's default storage.</summary>
    [JsonStringEnumMemberName("storage.storageClass")]
    StorageClass = 10,

    /// <summary>Mounting an operator-provided ConfigMap. Fallback: the mount is skipped.</summary>
    [JsonStringEnumMemberName("config.configMapMounts")]
    ConfigMapMounts = 11,

    /// <summary>Provider-driven HTTP liveness and readiness checks. Fallback: health follows the container's state.</summary>
    [JsonStringEnumMemberName("health.http")]
    HttpHealth = 12,

    /// <summary>The <c>unsupportedPodPatch</c> escape hatch. Fallback: the patch is skipped.</summary>
    [JsonStringEnumMemberName("escape.podPatch")]
    PodPatch = 13,

    /// <summary>More than one replica of a <c>service</c> workload through <c>workload.replicas</c>. Fallback: one replica.</summary>
    [JsonStringEnumMemberName("workload.replicas")]
    Replicas = 14,

    /// <summary>Publishing a workload's external ports through a <c>NodePort</c> or <c>LoadBalancer</c> Service chosen in
    /// <c>network.externalService</c>. Fallback: the ports are reachable only the way the provider exposes the workload.</summary>
    [JsonStringEnumMemberName("network.externalService")]
    ExternalService = 15,

    /// <summary>A device granted by a cluster's device plugin through <c>privileges.deviceResources</c>. Fallback: no
    /// device is granted.</summary>
    [JsonStringEnumMemberName("privileges.deviceResources")]
    DeviceResource = 16,

    /// <summary>A scratch directory on the node's disk bounded by its size. Fallback: the directory has no size bound.</summary>
    [JsonStringEnumMemberName("storage.diskScratch")]
    DiskScratch = 17,

    /// <summary>Running without CPU or memory requests or limits. Fallback: the provider fills small defaults where the
    /// namespace requires them.</summary>
    [JsonStringEnumMemberName("resources.unbounded")]
    UnboundedResources = 18,
}

/// <summary>How a provider supports one <see cref="WorkloadFeature"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkloadFeatureSupport>))]
public enum WorkloadFeatureSupport
{
    /// <summary>The provider cannot do it anywhere. A workload that asks for it gets the feature's fallback.</summary>
    [JsonStringEnumMemberName("unsupported")]
    Unsupported = 0,

    /// <summary>The provider does it on every installation.</summary>
    [JsonStringEnumMemberName("supported")]
    Supported = 1,

    /// <summary>The provider can do it, but whether a given installation can depends on what is installed or configured
    /// there. Until the library detects it, the feature is treated as available.</summary>
    [JsonStringEnumMemberName("dependsOnInstallation")]
    DependsOnInstallation = 2,
}

/// <summary>How much a workload loses when a feature falls back.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkloadFeatureWeight>))]
public enum WorkloadFeatureWeight
{
    /// <summary>Nothing the workload observes while it runs: the fallback means the same on this provider, or only
    /// lifts a limit.</summary>
    [JsonStringEnumMemberName("none")]
    None = 0,

    /// <summary>The workload runs as declared but with less capacity or scheduling precision.</summary>
    [JsonStringEnumMemberName("performance")]
    Performance = 1,

    /// <summary>Part of what the workload declared does not happen.</summary>
    [JsonStringEnumMemberName("functional")]
    Functional = 2,

    /// <summary>The workload runs less isolated than the operator asked.</summary>
    [JsonStringEnumMemberName("security")]
    Security = 3,
}

/// <summary>The catalog of <see cref="WorkloadFeature"/> values and what a fallback of each costs.</summary>
public static class WorkloadFeatures
{
    /// <summary>Every feature of the catalog, in declaration order.</summary>
    public static IReadOnlyList<WorkloadFeature> All { get; } = Enum.GetValues<WorkloadFeature>();

    /// <summary>True when <paramref name="feature"/> is a member of the catalog.</summary>
    public static bool IsDefined(WorkloadFeature feature) => Enum.IsDefined(feature);

    /// <summary>What a workload loses when <paramref name="feature"/> falls back.</summary>
    public static WorkloadFeatureWeight WeightOf(WorkloadFeature feature) => feature switch
    {
        WorkloadFeature.PerNode => WorkloadFeatureWeight.None,
        WorkloadFeature.NodeSelector => WorkloadFeatureWeight.None,
        WorkloadFeature.StorageClass => WorkloadFeatureWeight.None,
        WorkloadFeature.SizedVolumes => WorkloadFeatureWeight.None,
        WorkloadFeature.HttpHealth => WorkloadFeatureWeight.None,
        WorkloadFeature.DiskScratch => WorkloadFeatureWeight.None,
        WorkloadFeature.CpuRequest => WorkloadFeatureWeight.Performance,
        WorkloadFeature.Replicas => WorkloadFeatureWeight.Performance,
        WorkloadFeature.UnboundedResources => WorkloadFeatureWeight.Performance,
        WorkloadFeature.UserNamespace => WorkloadFeatureWeight.Security,
        WorkloadFeature.AppArmor => WorkloadFeatureWeight.Security,
        WorkloadFeature.ScanPerNode => WorkloadFeatureWeight.Functional,
        WorkloadFeature.HostPort => WorkloadFeatureWeight.Functional,
        WorkloadFeature.OperatorNetworks => WorkloadFeatureWeight.Functional,
        WorkloadFeature.ConfigMapMounts => WorkloadFeatureWeight.Functional,
        WorkloadFeature.PodPatch => WorkloadFeatureWeight.Functional,
        WorkloadFeature.ExternalService => WorkloadFeatureWeight.Functional,
        WorkloadFeature.DeviceResource => WorkloadFeatureWeight.Functional,
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Not a member of the feature catalog."),
    };

    /// <summary>The wire name of <paramref name="feature"/>, such as <c>security.userNamespace</c>.</summary>
    public static string Wire(WorkloadFeature feature) => feature switch
    {
        WorkloadFeature.PerNode => "workload.perNode",
        WorkloadFeature.ScanPerNode => "workload.scanPerNode",
        WorkloadFeature.CpuRequest => "resources.cpuRequest",
        WorkloadFeature.NodeSelector => "placement.nodeSelector",
        WorkloadFeature.HostPort => "network.hostPort",
        WorkloadFeature.OperatorNetworks => "network.operatorNetworks",
        WorkloadFeature.UserNamespace => "security.userNamespace",
        WorkloadFeature.AppArmor => "security.appArmor",
        WorkloadFeature.SizedVolumes => "storage.sizedVolumes",
        WorkloadFeature.StorageClass => "storage.storageClass",
        WorkloadFeature.ConfigMapMounts => "config.configMapMounts",
        WorkloadFeature.HttpHealth => "health.http",
        WorkloadFeature.PodPatch => "escape.podPatch",
        WorkloadFeature.Replicas => "workload.replicas",
        WorkloadFeature.ExternalService => "network.externalService",
        WorkloadFeature.DeviceResource => "privileges.deviceResources",
        WorkloadFeature.DiskScratch => "storage.diskScratch",
        WorkloadFeature.UnboundedResources => "resources.unbounded",
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Not a member of the feature catalog."),
    };
}
