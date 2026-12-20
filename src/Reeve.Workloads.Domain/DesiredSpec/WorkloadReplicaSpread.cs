using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>Whether the replicas of a workload carry a soft spread over hosts: only a workload rendered as a
/// Deployment with more than one replica does.</summary>
public static class WorkloadReplicaSpread
{
    public static bool Applies(WorkloadDesiredSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Kind switch
        {
            WorkloadKind.Service or WorkloadKind.SingleNode => spec.Replicas > 1,
            WorkloadKind.PerNode or WorkloadKind.ScanPerNode => false,
            _ => throw new ArgumentOutOfRangeException(nameof(spec), spec.Kind, null),
        };
    }
}
