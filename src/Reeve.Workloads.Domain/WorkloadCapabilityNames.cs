using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Domain;

internal static class WorkloadCapabilityNames
{
    private static readonly (WorkloadCapability Capability, string Name)[] Names =
    [
        (WorkloadCapability.NetAdmin, "NET_ADMIN"),
        (WorkloadCapability.NetRaw, "NET_RAW"),
        (WorkloadCapability.SysAdmin, "SYS_ADMIN"),
        (WorkloadCapability.NetBindService, "NET_BIND_SERVICE"),
        (WorkloadCapability.SetUid, "SETUID"),
        (WorkloadCapability.SetGid, "SETGID"),
    ];

    private static readonly Dictionary<WorkloadCapability, string> ByCapability =
        Names.ToDictionary(n => n.Capability, n => n.Name);

    private static readonly Dictionary<string, WorkloadCapability> ByName =
        Names.ToDictionary(n => n.Name, n => n.Capability, StringComparer.Ordinal);

    public static string Allowed { get; } = string.Join(", ", Names.Select(n => n.Name));

    public static string Wire(WorkloadCapability capability) =>
        ByCapability.TryGetValue(capability, out var name)
            ? name
            : throw new ArgumentOutOfRangeException(nameof(capability), capability, "Capability has no wire name.");

    public static WorkloadCapability? Parse(string? name) =>
        name is not null && ByName.TryGetValue(name, out var capability) ? capability : null;

    public static bool RequiresRunAsRoot(WorkloadCapability capability) =>
        capability is WorkloadCapability.SetUid or WorkloadCapability.SetGid;
}
