using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesWorkloadReader
{
    private readonly ILogger _logger;

    public KubernetesWorkloadReader(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<KubernetesWorkloadRaw?> ReadAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);

        var objects = await KubernetesApiCalls.BestEffortAsync(
            () => ReadObjectsAsync(client, @namespace, labelSelector, ct),
            ex => _logger.WorkloadObjectReadFailed(ex, labelSelector, @namespace),
            ct).ConfigureAwait(false);
        if (objects is null)
        {
            return null;
        }

        var jobs = await KubernetesApiCalls.BestEffortAsync(
            async () => KubernetesWorkloadProjection.MapJobs(
                await client.BatchV1.ListNamespacedJobAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct)
                    .ConfigureAwait(false)),
            ex => _logger.ScanJobListFailed(ex, labelSelector, @namespace),
            ct).ConfigureAwait(false) ?? Array.Empty<KubernetesJobRaw>();

        var (deployment, daemonSet) = objects;
        if (deployment is null && daemonSet is null)
        {
            return KubernetesWorkloadProjection.NotFound(jobs);
        }

        var pods = await KubernetesApiCalls.BestEffortAsync(
            () => client.CoreV1.ListNamespacedPodAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct),
            ex => _logger.WorkloadPodReadFailed(ex, labelSelector, @namespace),
            ct).ConfigureAwait(false);

        var events = await ReadEventsAsync(
            client, @namespace, InvolvedNames(deployment?.Metadata?.Name ?? daemonSet?.Metadata?.Name, pods), ct).ConfigureAwait(false);

        var mountedClaims = KubernetesWorkloadProjection.MountedClaimNames(deployment, daemonSet);
        var existingClaims = mountedClaims.Count == 0
            ? null
            : await KubernetesWorkloadProjection.ReadClaimNamesAsync(client, @namespace, _logger, ct).ConfigureAwait(false);

        var refusal = await KubernetesCreationRefusalReader.ReadAsync(
            client, @namespace, labelSelector, deployment, pods, _logger, ct).ConfigureAwait(false);

        return KubernetesWorkloadProjection.Build(
            deployment, daemonSet, pods, events, jobs, podsRead: pods is not null, existingClaims, refusal);
    }

    private static async Task<WorkloadObjects> ReadObjectsAsync(
        IKubernetes client, string @namespace, string labelSelector, CancellationToken ct)
    {
        var deployments = await client.AppsV1.ListNamespacedDeploymentAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct)
            .ConfigureAwait(false);
        var daemonSets = await client.AppsV1.ListNamespacedDaemonSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct)
            .ConfigureAwait(false);

        return new WorkloadObjects(deployments?.Items?.FirstOrDefault(), daemonSets?.Items?.FirstOrDefault());
    }

    private static List<string> InvolvedNames(string? workloadName, V1PodList? pods)
    {
        var involvedNames = new List<string>();
        if (!string.IsNullOrEmpty(workloadName))
        {
            involvedNames.Add(workloadName);
        }

        foreach (var pod in pods?.Items ?? new List<V1Pod>())
        {
            if (pod.Metadata?.Name is { Length: > 0 } podName)
            {
                involvedNames.Add(podName);
            }
        }

        return involvedNames;
    }

    private async Task<Corev1EventList?> ReadEventsAsync(
        IKubernetes client, string @namespace, List<string> involvedNames, CancellationToken ct)
    {
        var eventItems = new List<Corev1Event>();
        foreach (var involvedName in involvedNames)
        {
            var slice = await KubernetesApiCalls.BestEffortAsync(
                () => client.CoreV1.ListNamespacedEventAsync(
                    @namespace, fieldSelector: $"involvedObject.name={involvedName}", cancellationToken: ct),
                ex => _logger.WorkloadEventReadFailed(ex, involvedName, @namespace),
                ct).ConfigureAwait(false);
            if (slice?.Items is { Count: > 0 } items)
            {
                eventItems.AddRange(items);
            }
        }

        return eventItems.Count > 0 ? new Corev1EventList { Items = eventItems } : null;
    }

    private sealed record WorkloadObjects(V1Deployment? Deployment, V1DaemonSet? DaemonSet);
}
