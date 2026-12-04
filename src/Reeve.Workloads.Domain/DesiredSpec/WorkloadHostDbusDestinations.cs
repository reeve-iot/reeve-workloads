using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>The well-known bus names a <c>hostDbus</c> workload calls: its <c>dbus-service</c> host requirements,
/// distinct and in ordinal order. A name the parser would refuse is left out, so a hand-built manifest gains nothing.</summary>
internal static class WorkloadHostDbusDestinations
{
    internal static IReadOnlyList<string> For(WorkloadManifest workload)
    {
        ArgumentNullException.ThrowIfNull(workload);
        if (workload.Privileges?.HostDbus != true)
            return [];

        return workload.HostRequirements
            .Where(r => r.Kind == HostRequirementKind.DbusService && HostDbusAppArmorProfile.IsAllowedDestination(r.Name))
            .Select(r => r.Name!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
    }
}
