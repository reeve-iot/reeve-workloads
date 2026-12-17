using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Domain.Network;

/// <summary>The network attachment names a workload is applied with.</summary>
public static class WorkloadNetworkAttachments
{
    /// <summary>The names the reconcile applies, in order and without duplicates: the reserved
    /// <c>network.attachments</c> parameter first, then each filled slot of the manifest in declaration order. Empty
    /// unless the resolved <c>network.mode</c> is <c>operatorNetwork</c>, because every other mode applies no
    /// attachment. A host pins exactly this list.</summary>
    /// <param name="workload">The manifest the parameters were resolved for.</param>
    /// <param name="resolvedParameters">The resolved parameters of the instance.</param>
    public static IReadOnlyList<string> Resolve(
        WorkloadManifest workload, IReadOnlyDictionary<string, string> resolvedParameters)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(resolvedParameters);

        return WorkloadNetworkResolution.AppliedAttachments(
            workload.Network, (IReadOnlyDictionary<string, string?>)resolvedParameters);
    }
}
