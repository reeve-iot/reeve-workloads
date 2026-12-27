using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Abstractions.Domain;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesWorkloadProjection
{
    public static KubernetesWorkloadRaw NotFound(IReadOnlyList<KubernetesJobRaw> jobs) =>
        jobs.Count == 0
            ? KubernetesWorkloadRaw.NotFound()
            : new KubernetesWorkloadRaw { Found = false, Jobs = jobs };

    public static KubernetesWorkloadRaw Build(
        V1Deployment? deployment, V1DaemonSet? daemonSet, V1PodList? pods, Corev1EventList? events,
        IReadOnlyList<KubernetesJobRaw> jobs, bool podsRead, IReadOnlySet<string>? existingClaims,
        KubernetesCreationRefusal refusal = default)
    {
        IReadOnlyList<string> missingClaims = existingClaims is null
            ? []
            : MountedClaimNames(deployment, daemonSet).Where(c => !existingClaims.Contains(c)).ToList();

        var podItems = pods?.Items ?? new List<V1Pod>();
        var summary = KubernetesPodSummary.Of(podItems);

        int? desired;
        int? ready;
        int? updated;
        bool rolloutCurrent;
        string kind;
        if (deployment is not null)
        {
            kind = "Deployment";
            desired = deployment.Spec?.Replicas;
            ready = deployment.Status?.ReadyReplicas;
            updated = deployment.Status?.UpdatedReplicas;
            rolloutCurrent = ControllerObserved(deployment.Metadata?.Generation, deployment.Status?.ObservedGeneration)
                && desired is { } d
                && (updated ?? 0) >= d
                && (deployment.Status?.Replicas ?? 0) <= (updated ?? 0);
        }
        else
        {
            kind = "DaemonSet";
            desired = daemonSet!.Status?.DesiredNumberScheduled;
            ready = daemonSet.Status?.NumberReady;
            updated = daemonSet.Status?.UpdatedNumberScheduled;
            rolloutCurrent = ControllerObserved(daemonSet.Metadata?.Generation, daemonSet.Status?.ObservedGeneration)
                && desired is { } d
                && (updated ?? 0) >= d;
        }

        return new KubernetesWorkloadRaw
        {
            Found = true,
            Kind = kind,
            DesiredReplicas = desired,
            RenderedReplicas = RenderedReplicas(deployment),
            ReadyReplicas = ready,
            UpdatedReplicas = updated,
            RolloutCurrent = rolloutCurrent,
            PodRestartCount = summary.RestartCount,
            ObservedImage = summary.ObservedImage,
            Events = MapEvents(events, deployment, daemonSet, podItems),
            BlockedPodEvents = BlockedPodEvents(events, podItems),
            AllPodsRunning = summary.AllRunning,
            AnyPodFailed = summary.AnyFailed,
            HasPods = podItems.Count > 0,
            PodBlockReason = KubernetesPodBlockReason.Describe(podItems),
            CreationRefusal = refusal,
            PodsRead = podsRead,
            Jobs = jobs,
            MissingClaims = missingClaims,
        };
    }

    private static int? RenderedReplicas(V1Deployment? deployment)
        => deployment?.Metadata?.Annotations is { } annotations
            && annotations.TryGetValue(KubernetesWorkloadRenderer.ReplicasAnnotationKey, out var raw)
            && int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
            && count >= 1
                ? count
                : null;

    private static bool ControllerObserved(long? generation, long? observedGeneration)
        => generation is { } current && observedGeneration is { } observed && observed >= current;

    public static List<string> MountedClaimNames(V1Deployment? deployment, V1DaemonSet? daemonSet)
    {
        var volumes = deployment?.Spec?.Template?.Spec?.Volumes ?? daemonSet?.Spec?.Template?.Spec?.Volumes;
        return volumes is null
            ? []
            : volumes
                .Select(v => v.PersistentVolumeClaim?.ClaimName)
                .OfType<string>()
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
    }

    public static async Task<IReadOnlySet<string>?> ReadClaimNamesAsync(
        IKubernetes client, string @namespace, ILogger logger, CancellationToken ct)
    {
        try
        {
            var claims = await client.CoreV1.ListNamespacedPersistentVolumeClaimAsync(@namespace, cancellationToken: ct)
                .ConfigureAwait(false);
            if (claims?.Items is not { } items)
            {
                return null;
            }

            return items
                .Select(c => c.Metadata?.Name)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.ClaimListFailed(ex, @namespace);
            return null;
        }
    }

    public static IReadOnlyList<KubernetesJobRaw> MapJobs(V1JobList? jobList)
    {
        var items = jobList?.Items;
        if (items is null || items.Count == 0)
        {
            return Array.Empty<KubernetesJobRaw>();
        }

        var result = new List<KubernetesJobRaw>(items.Count);
        foreach (var job in items)
        {
            var status = job.Status;
            result.Add(new KubernetesJobRaw
            {
                Name = job.Metadata?.Name ?? string.Empty,
                NodeName = ScanNodeName(job),
                Succeeded = status?.Succeeded ?? 0,
                Failed = status?.Failed ?? 0,
                Active = status?.Active ?? 0,
                Suspended = job.Spec?.Suspend ?? false,
                CompletionTime = status?.CompletionTime is { } completedAt
                    ? new DateTimeOffset(DateTime.SpecifyKind(completedAt, DateTimeKind.Utc), TimeSpan.Zero)
                    : null,
            });
        }

        return result;
    }

    private static string? ScanNodeName(V1Job job)
    {
        var pinned = job.Spec?.Template?.Spec?.NodeName;
        if (!string.IsNullOrWhiteSpace(pinned))
        {
            return pinned;
        }

        return job.Metadata?.Labels is { } labels
            && labels.TryGetValue(WorkloadResourceLabels.ScanNodeLabelKey, out var labelled)
            && !string.IsNullOrWhiteSpace(labelled)
                ? labelled
                : null;
    }

    private static List<(DateTimeOffset At, string Reason, string Message, bool Warning)> MapEvents(
        Corev1EventList? events, V1Deployment? deployment, V1DaemonSet? daemonSet, IList<V1Pod> pods)
    {
        if (events?.Items is not { Count: > 0 } items)
        {
            return [];
        }

        return Project(items, InterestedNames(deployment, daemonSet, pods));
    }

    private static List<(DateTimeOffset At, string Reason, string Message, bool Warning)> BlockedPodEvents(
        Corev1EventList? events, IList<V1Pod> pods)
    {
        if (events?.Items is not { Count: > 0 } items)
        {
            return [];
        }

        var blockedNames = pods
            .Where(p => string.Equals(p.Status?.Phase, "Pending", StringComparison.Ordinal))
            .Select(p => p.Metadata?.Name)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        return blockedNames.Count == 0 ? [] : Project(items, blockedNames);
    }

    private static List<(DateTimeOffset At, string Reason, string Message, bool Warning)> Project(
        IList<Corev1Event> items, HashSet<string> interestedNames)
    {
        var mapped = new List<(DateTimeOffset At, string Reason, string Message, bool Warning)>();
        foreach (var e in items)
        {
            var involvedName = e.InvolvedObject?.Name;
            if (involvedName is null || !interestedNames.Contains(involvedName))
            {
                continue;
            }

            var at = e.LastTimestamp ?? e.EventTime ?? e.FirstTimestamp ?? e.Metadata?.CreationTimestamp;
            mapped.Add((
                at.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(at.Value, DateTimeKind.Utc)) : DateTimeOffset.MinValue,
                e.Reason ?? string.Empty,
                e.Message ?? string.Empty,
                string.Equals(e.Type, "Warning", StringComparison.Ordinal)));
        }

        return mapped
            .OrderBy(m => m.At)
            .TakeLast(KubernetesStatusMapper.RecentEventCap)
            .Select(m => (m.At, m.Reason, m.Message, m.Warning))
            .ToList();
    }

    private static HashSet<string> InterestedNames(V1Deployment? deployment, V1DaemonSet? daemonSet, IList<V1Pod> pods)
    {
        var interestedNames = new HashSet<string>(StringComparer.Ordinal);
        if (deployment?.Metadata?.Name is { } dn) interestedNames.Add(dn);
        if (daemonSet?.Metadata?.Name is { } dsn) interestedNames.Add(dsn);
        foreach (var pod in pods)
        {
            if (pod.Metadata?.Name is { } pn) interestedNames.Add(pn);
        }

        return interestedNames;
    }
}
