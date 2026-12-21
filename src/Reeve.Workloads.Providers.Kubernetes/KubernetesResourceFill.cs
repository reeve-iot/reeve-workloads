using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.DesiredSpec;

namespace Reeve.Workloads.Providers.Kubernetes;

internal sealed record ResourceFillDecision
{
    public static ResourceFillDecision Nothing { get; } = new() { Fills = new Dictionary<FillResource, long>() };

    public required IReadOnlyDictionary<FillResource, long> Fills { get; init; }

    public WorkloadFeatureDegradation? Degradation { get; init; }

    public string? Refusal { get; init; }
}

internal static class KubernetesResourceFill
{
    private const long RequestCpuMillicores = 10;
    private const long RequestMemoryBytes = 32L * 1024 * 1024;
    private const long LimitCpuMillicores = 1000;
    private const long LimitMemoryBytes = 1024L * 1024 * 1024;

    private static readonly FillResource[] Order =
        [FillResource.RequestsCpu, FillResource.RequestsMemory, FillResource.LimitsCpu, FillResource.LimitsMemory];

    public static ResourceFillDecision Decide(
        ResolvedResources? declared, int podShares, NamespaceResourceConstraints constraints)
    {
        ArgumentNullException.ThrowIfNull(constraints);
        var perReplicaDivisor = Math.Max(1, podShares);
        var fills = new Dictionary<FillResource, long>();
        var quotaNames = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var resource in Order)
        {
            var tracking = constraints.Quotas.Where(quota => quota.Tracked.ContainsKey(resource)).ToList();
            if (tracking.Count == 0 || IsDeclared(declared, resource) || constraints.LimitRangeDefaults.Contains(resource))
            {
                continue;
            }

            var own = constraints.OwnUsageOf(resource);
            var tightest = tracking.MinBy(quota => quota.Tracked[resource].RoomWith(own))!;
            var room = tightest.Tracked[resource].RoomWith(own) / perReplicaDivisor;
            var request = RequestOf(resource);
            if (!IsRequest(resource) && PinsRequestToLimit(declared, constraints, fills, request))
            {
                fills[request] = ValueFor(request, room, 0);
            }

            var value = ValueFor(resource, room, DeclaredOrFilled(declared, fills, request));
            if (value <= 0 || value > room)
            {
                return Refused(tightest.Name, resource, room, perReplicaDivisor, value);
            }

            fills[resource] = value;
            foreach (var quota in tracking)
            {
                quotaNames.Add(quota.Name);
            }
        }

        return fills.Count == 0
            ? ResourceFillDecision.Nothing
            : new ResourceFillDecision { Fills = fills, Degradation = Degradation(fills, quotaNames) };
    }

    public static void Apply(RenderedKubernetesObjects rendered, ResourceFillDecision decision)
    {
        ArgumentNullException.ThrowIfNull(rendered);
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Fills.Count == 0)
        {
            return;
        }

        var templates = new List<V1PodTemplateSpec?>
        {
            rendered.Deployment?.Spec?.Template,
            rendered.DaemonSet?.Spec?.Template,
        };
        templates.AddRange(rendered.Jobs.Select(job => job.Spec?.Template));

        foreach (var spec in templates.Select(template => template?.Spec).OfType<V1PodSpec>())
        {
            foreach (var container in (spec.Containers ?? []).Concat(spec.InitContainers ?? []))
            {
                Fill(container, decision.Fills);
            }
        }
    }

    public static int PodSharesOf(WorkloadDesiredSpec spec) => spec.Kind switch
    {
        WorkloadKind.Service => Math.Max(1, spec.Replicas)
            + (KubernetesWorkloadRenderer.DeploymentStrategyType(spec) == "RollingUpdate" ? KubernetesWorkloadRenderer.RollingMaxSurge : 0),
        WorkloadKind.ScanPerNode => Math.Max(1, spec.ScanReadyNodeNames?.Count ?? 0),
        _ => 1,
    };

    public static string Key(FillResource resource) => resource switch
    {
        FillResource.RequestsCpu => "requests.cpu",
        FillResource.RequestsMemory => "requests.memory",
        FillResource.LimitsCpu => "limits.cpu",
        FillResource.LimitsMemory => "limits.memory",
        _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, null),
    };

    public static string Format(FillResource resource, long value) => IsCpu(resource) ? FormatCpu(value) : FormatMemory(value);

    private static void Fill(V1Container container, IReadOnlyDictionary<FillResource, long> fills)
    {
        foreach (var (resource, value) in fills)
        {
            container.Resources ??= new V1ResourceRequirements();
            var isRequest = IsRequest(resource);
            var map = isRequest
                ? container.Resources.Requests ??= new Dictionary<string, ResourceQuantity>()
                : container.Resources.Limits ??= new Dictionary<string, ResourceQuantity>();
            var name = IsCpu(resource) ? "cpu" : "memory";
            map.TryAdd(name, new ResourceQuantity(Format(resource, value)));
        }
    }

    private static long ValueFor(FillResource resource, long room, long request) => resource switch
    {
        FillResource.RequestsCpu => RequestCpuMillicores,
        FillResource.RequestsMemory => RequestMemoryBytes,
        FillResource.LimitsCpu => Math.Max(Math.Min(LimitCpuMillicores, room), request),
        FillResource.LimitsMemory => Math.Max(Math.Min(LimitMemoryBytes, room), request),
        _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, null),
    };

    private static ResourceFillDecision Refused(string quota, FillResource resource, long room, int divisor, long needed)
    {
        var perReplica = divisor > 1 ? $" for each of the {divisor.ToString(CultureInfo.InvariantCulture)} replicas" : string.Empty;
        return new ResourceFillDecision
        {
            Fills = new Dictionary<FillResource, long>(),
            Refusal = $"The namespace's resource quota '{quota}' leaves {Format(resource, room)} of {Key(resource)}{perReplica}, "
                + $"but the workload needs at least {Format(resource, Math.Max(needed, 1))} and declares none itself. "
                + "Raise the quota or set the workload's resources.",
        };
    }

    private static WorkloadFeatureDegradation Degradation(IReadOnlyDictionary<FillResource, long> fills, IEnumerable<string> quotaNames)
    {
        var values = string.Join(", ", Order.Where(fills.ContainsKey).Select(resource => $"{Key(resource)} {Format(resource, fills[resource])}"));
        var quotas = string.Join(", ", quotaNames.Select(name => $"'{name}'"));
        return new WorkloadFeatureDegradation
        {
            Feature = WorkloadFeature.UnboundedResources,
            Reason = WorkloadDegradationReason.ResourceQuota,
            Message = $"The namespace's resource quota {quotas} requires CPU or memory values the workload does not declare; "
                + $"the provider set {values}.",
        };
    }

    private static bool PinsRequestToLimit(
        ResolvedResources? declared, NamespaceResourceConstraints constraints, IReadOnlyDictionary<FillResource, long> fills, FillResource request)
        => !fills.ContainsKey(request)
            && !constraints.LimitRangeDefaults.Contains(request)
            && !Has(request == FillResource.RequestsCpu ? declared?.RequestsCpu : declared?.RequestsMemory);

    private static FillResource RequestOf(FillResource resource) => resource switch
    {
        FillResource.LimitsCpu => FillResource.RequestsCpu,
        FillResource.LimitsMemory => FillResource.RequestsMemory,
        _ => resource,
    };

    private static long DeclaredOrFilled(ResolvedResources? declared, IReadOnlyDictionary<FillResource, long> fills, FillResource request)
    {
        if (fills.TryGetValue(request, out var filled))
        {
            return filled;
        }

        var text = request == FillResource.RequestsCpu ? declared?.RequestsCpu : declared?.RequestsMemory;
        var kind = request == FillResource.RequestsCpu ? ResourceQuantityKind.Cpu : ResourceQuantityKind.Memory;
        return ResourceQuantityPolicy.TryParseForRender(kind, text, out var parsed) ? parsed : 0;
    }

    private static bool IsDeclared(ResolvedResources? declared, FillResource resource)
    {
        return resource switch
        {
            FillResource.RequestsCpu => Has(declared?.RequestsCpu) || Has(declared?.LimitsCpu),
            FillResource.RequestsMemory => Has(declared?.RequestsMemory) || Has(declared?.LimitsMemory),
            FillResource.LimitsCpu => Has(declared?.LimitsCpu),
            FillResource.LimitsMemory => Has(declared?.LimitsMemory),
            _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, null),
        };
    }

    private static bool Has(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool IsRequest(FillResource resource) => resource is FillResource.RequestsCpu or FillResource.RequestsMemory;

    private static bool IsCpu(FillResource resource) => resource is FillResource.RequestsCpu or FillResource.LimitsCpu;

    private static string FormatCpu(long millicores)
        => millicores % 1000 == 0
            ? (millicores / 1000).ToString(CultureInfo.InvariantCulture)
            : millicores.ToString(CultureInfo.InvariantCulture) + "m";

    private static string FormatMemory(long bytes)
    {
        const long Ki = 1024;
        const long Mi = Ki * 1024;
        const long Gi = Mi * 1024;
        return bytes switch
        {
            > 0 when bytes % Gi == 0 => (bytes / Gi).ToString(CultureInfo.InvariantCulture) + "Gi",
            > 0 when bytes % Mi == 0 => (bytes / Mi).ToString(CultureInfo.InvariantCulture) + "Mi",
            > 0 when bytes % Ki == 0 => (bytes / Ki).ToString(CultureInfo.InvariantCulture) + "Ki",
            _ => bytes.ToString(CultureInfo.InvariantCulture),
        };
    }
}
