using System.Collections.Generic;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Providers.Kubernetes;

internal static class KubernetesDegradations
{
    public static WorkloadFeatureDegradation PodPatchNotAllowed() => new()
    {
        Feature = WorkloadFeature.PodPatch,
        Reason = WorkloadDegradationReason.InstallationSetting,
        Message = "The workload declares an unsupportedPodPatch, which this installation does not allow "
            + "(the Kubernetes provider's allowUnsupportedOverrides is off); the patch is skipped.",
    };

    public static WorkloadFeatureDegradation PodPatchEscalates(IReadOnlyList<string> violations) => new()
    {
        Feature = WorkloadFeature.PodPatch,
        Reason = WorkloadDegradationReason.Escalation,
        Message = "The workload's unsupportedPodPatch would grant more than its declared privileges: "
            + string.Join("; ", violations) + "; the patch is skipped.",
    };
}
