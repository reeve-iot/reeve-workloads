using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Core.Providers;

internal static class WorkloadDegradationPreflight
{
    public static WorkloadPreflightResult Append(WorkloadPreflightResult result, WorkloadDesiredSpec spec)
    {
        if (spec.Degradations.Count == 0)
        {
            return result;
        }

        return result with { Checks = [.. result.Checks, .. spec.Degradations.Select(PreflightCheck.ForDegradation)] };
    }
}
