using System.Globalization;
using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Domain.DesiredSpec;

internal sealed record WorkloadRunAsIdentity(int? User, int? Group, int? FsGroup)
{
    internal bool IsEmpty => User is null && Group is null && FsGroup is null;
}

internal static class WorkloadRunAs
{
    internal static readonly IReadOnlyList<string> ParameterNames =
    [
        WorkloadParameterResolver.RunAsUserParameterName,
        WorkloadParameterResolver.RunAsGroupParameterName,
        WorkloadParameterResolver.FsGroupParameterName,
    ];

    internal static WorkloadRunAsIdentity Resolve(WorkloadManifest workload, Func<string, string?> lookup)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(lookup);
        return new WorkloadRunAsIdentity(
            Read(workload, WorkloadParameterResolver.RunAsUserParameterName, lookup),
            Read(workload, WorkloadParameterResolver.RunAsGroupParameterName, lookup),
            Read(workload, WorkloadParameterResolver.FsGroupParameterName, lookup));
    }

    internal static int? ParseId(string raw)
        => int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    private static int? Read(WorkloadManifest workload, string name, Func<string, string?> lookup)
    {
        var raw = lookup(name);
        if (string.IsNullOrWhiteSpace(raw))
            raw = WorkloadReservedParameters.SynthesizedDefault(workload, name);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        return ParseId(raw)
            ?? throw new WorkloadParameterResolutionException(name, $"'{raw}' is not a numeric ID from 0 to {int.MaxValue}.");
    }
}
