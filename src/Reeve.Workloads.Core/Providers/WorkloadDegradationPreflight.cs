using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Core.Providers;

internal static class WorkloadDegradationPreflight
{
    public const string IdPrefix = "feature-degraded:";

    public static WorkloadPreflightResult Append(WorkloadPreflightResult result, WorkloadDesiredSpec spec)
    {
        if (spec.Degradations.Count == 0)
        {
            return result;
        }

        return result with { Checks = [.. result.Checks, .. spec.Degradations.Select(Check)] };
    }

    internal static PreflightCheck Check(WorkloadFeatureDegradation degradation)
    {
        var id = IdPrefix + WorkloadFeatures.Wire(degradation.Feature);
        return degradation.Weight is WorkloadFeatureWeight.Functional or WorkloadFeatureWeight.Security
            ? PreflightCheck.Fail(id, PreflightSeverity.Warning, degradation.Message)
            : PreflightCheck.Pass(id, degradation.Message);
    }
}
