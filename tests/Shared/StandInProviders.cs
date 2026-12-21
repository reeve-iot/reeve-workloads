using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Tests.Shared;

internal static class StandInProviders
{
    public static WorkloadProviderId KubernetesId { get; } = WorkloadProviderId.Parse("kubernetes");

    public static WorkloadProviderId DockerId { get; } = WorkloadProviderId.Parse("docker");

    public static WorkloadProviderId ManualId { get; } = WorkloadProviderId.Parse("manual");

    public static WorkloadProviderDescriptor Kubernetes { get; } = new()
    {
        Id = KubernetesId,
        DisplayName = "Kubernetes",
        LocationNoun = "cluster",
        ReadsStatusInBatches = true,
        Features = new Dictionary<WorkloadFeature, WorkloadFeatureSupport>
        {
            [WorkloadFeature.PerNode] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.ScanPerNode] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.CpuRequest] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.NodeSelector] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.OperatorNetworks] = WorkloadFeatureSupport.DependsOnInstallation,
            [WorkloadFeature.UserNamespace] = WorkloadFeatureSupport.DependsOnInstallation,
            [WorkloadFeature.AppArmor] = WorkloadFeatureSupport.DependsOnInstallation,
            [WorkloadFeature.SizedVolumes] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.StorageClass] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.ConfigMapMounts] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.HttpHealth] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.PodPatch] = WorkloadFeatureSupport.DependsOnInstallation,
            [WorkloadFeature.Replicas] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.ExternalService] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.DeviceResource] = WorkloadFeatureSupport.DependsOnInstallation,
            [WorkloadFeature.DiskScratch] = WorkloadFeatureSupport.Supported,
        },
        DevicePassthroughRequiresPrivileged = true,
    };

    public static WorkloadProviderDescriptor Docker { get; } = new()
    {
        Id = DockerId,
        DisplayName = "Docker",
        LocationNoun = "docker host",
        RequiresRfc1123AttachmentNames = false,
        SchedulesAcrossNodes = false,
        ReadsStatusInBatches = true,
        Features = new Dictionary<WorkloadFeature, WorkloadFeatureSupport>
        {
            [WorkloadFeature.ScanPerNode] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.HostPort] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.OperatorNetworks] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.AppArmor] = WorkloadFeatureSupport.DependsOnInstallation,
        },
        SetsGroupOnlyWithUser = true,
    };

    public static WorkloadProviderDescriptor Manual { get; } = new()
    {
        Id = ManualId,
        DisplayName = "Manual",
        LocationNoun = "operator's host",
        Materializes = false,
        SchedulesAcrossNodes = false,
        DevicePassthroughRequiresPrivileged = true,
        SetsGroupOnlyWithUser = true,
        Features = new Dictionary<WorkloadFeature, WorkloadFeatureSupport>
        {
            [WorkloadFeature.PerNode] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.ScanPerNode] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.CpuRequest] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.NodeSelector] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.OperatorNetworks] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.SizedVolumes] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.StorageClass] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.ConfigMapMounts] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.HttpHealth] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.PodPatch] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.Replicas] = WorkloadFeatureSupport.Supported,
            [WorkloadFeature.DiskScratch] = WorkloadFeatureSupport.Supported,
        },
    };

    public static WorkloadProviderDescriptor For(WorkloadProviderId id)
        => id == KubernetesId ? Kubernetes
            : id == DockerId ? Docker
            : id == ManualId ? Manual
            : new WorkloadProviderDescriptor { Id = id };
}
