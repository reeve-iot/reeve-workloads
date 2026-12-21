using System;
using System.Collections.Generic;

namespace Reeve.Workloads.Providers.Kubernetes;

internal enum FillResource
{
    RequestsCpu = 0,

    RequestsMemory = 1,

    LimitsCpu = 2,

    LimitsMemory = 3,
}

internal sealed record QuotaTracking(long Hard, long Used)
{
    public long RoomWith(long ownUsage) => Math.Clamp(Hard - Used + ownUsage, 0, Hard);
}

internal sealed record ClusterResourceQuota
{
    public required string Name { get; init; }

    public IReadOnlyDictionary<FillResource, QuotaTracking> Tracked { get; init; } = new Dictionary<FillResource, QuotaTracking>();
}

internal sealed record NamespaceResourceConstraints
{
    public static NamespaceResourceConstraints None { get; } = new();

    public IReadOnlyList<ClusterResourceQuota> Quotas { get; init; } = [];

    public IReadOnlySet<FillResource> LimitRangeDefaults { get; init; } = new HashSet<FillResource>();

    public IReadOnlyDictionary<FillResource, long> OwnUsage { get; init; } = new Dictionary<FillResource, long>();

    public long OwnUsageOf(FillResource resource) => OwnUsage.TryGetValue(resource, out var value) ? value : 0;
}
