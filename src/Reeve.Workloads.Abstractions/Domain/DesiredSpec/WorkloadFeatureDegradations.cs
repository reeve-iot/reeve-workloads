using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Abstractions.Domain.DesiredSpec;

internal static class WorkloadFeatureDegradations
{
    public static WorkloadFeatureDegradation Unsupported(WorkloadFeature feature, WorkloadProviderDescriptor provider, string asked, string instead)
        => new()
        {
            Feature = feature,
            Reason = WorkloadDegradationReason.ProviderUnsupported,
            Message = $"{asked}, which the {provider.Label} provider does not support; {instead}.",
        };

    public static WorkloadFeatureDegradation Replicas(WorkloadDegradationReason reason, string message) => new()
    {
        Feature = WorkloadFeature.Replicas,
        Reason = reason,
        Message = message,
    };

    public static WorkloadFeatureDegradation AttachmentNotApplied(string message) => new()
    {
        Feature = WorkloadFeature.OperatorNetworks,
        Reason = WorkloadDegradationReason.InvalidValue,
        Message = message,
    };

    public static WorkloadFeatureDegradation UserNamespaceSkippedForHostNetwork() => new()
    {
        Feature = WorkloadFeature.UserNamespace,
        Reason = WorkloadDegradationReason.HostNetwork,
        Message = "security.userNamespace is on, but this workload runs on the host network, which cannot be combined "
            + "with a user namespace; it runs without one.",
    };

    public static WorkloadFeatureDegradation UserNamespaceSkippedForDevicePassthrough() => new()
    {
        Feature = WorkloadFeature.UserNamespace,
        Reason = WorkloadDegradationReason.DevicePassthrough,
        Message = "security.userNamespace is on, but this workload binds a device, which its provider opens only from a "
            + "privileged container, and a privileged container in a user namespace holds no host privilege; it runs "
            + "without one.",
    };
}
