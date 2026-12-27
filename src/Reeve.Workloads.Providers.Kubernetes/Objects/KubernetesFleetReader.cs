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

internal sealed class KubernetesFleetReader
{
    private const string LabelSelector = WorkloadResourceLabels.InstanceLabelKey;

    private readonly ILogger _logger;

    public KubernetesFleetReader(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<IReadOnlyDictionary<Guid, KubernetesWorkloadRaw>> ReadAsync(
        IKubernetes client, string @namespace, IReadOnlyList<Guid> instanceIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(instanceIds);

        var wanted = new HashSet<Guid>(instanceIds);
        var raws = new Dictionary<Guid, KubernetesWorkloadRaw>(wanted.Count);
        if (wanted.Count == 0)
        {
            return raws;
        }

        var objects = await KubernetesApiCalls.BestEffortAsync(
            () => ReadObjectsAsync(client, @namespace, ct),
            ex => _logger.FleetObjectReadFailed(ex, @namespace),
            ct).ConfigureAwait(false);
        if (objects is null)
        {
            return raws;
        }

        var jobList = await KubernetesApiCalls.BestEffortAsync(
            () => client.BatchV1.ListNamespacedJobAsync(@namespace, labelSelector: LabelSelector, cancellationToken: ct),
            ex => _logger.FleetJobListFailed(ex, @namespace),
            ct).ConfigureAwait(false);
        var podList = await KubernetesApiCalls.BestEffortAsync(
            () => client.CoreV1.ListNamespacedPodAsync(@namespace, labelSelector: LabelSelector, cancellationToken: ct),
            ex => _logger.FleetPodListFailed(ex, @namespace),
            ct).ConfigureAwait(false);
        var events = await KubernetesApiCalls.BestEffortAsync(
            () => client.CoreV1.ListNamespacedEventAsync(@namespace, cancellationToken: ct),
            ex => _logger.FleetEventListFailed(ex, @namespace),
            ct).ConfigureAwait(false);

        var deploymentsByInstance = IndexOne(objects.Deployments?.Items, d => d.Metadata?.Labels, wanted);
        var daemonSetsByInstance = IndexOne(objects.DaemonSets?.Items, d => d.Metadata?.Labels, wanted);

        var anyMountsClaim = deploymentsByInstance.Values.Any(d => KubernetesWorkloadProjection.MountedClaimNames(d, null).Count > 0)
            || daemonSetsByInstance.Values.Any(d => KubernetesWorkloadProjection.MountedClaimNames(null, d).Count > 0);
        var existingClaims = anyMountsClaim
            ? await KubernetesWorkloadProjection.ReadClaimNamesAsync(client, @namespace, _logger, ct).ConfigureAwait(false)
            : null;
        var fleet = new FleetLists(
            deploymentsByInstance,
            daemonSetsByInstance,
            IndexMany(jobList?.Items, j => j.Metadata?.Labels, wanted),
            podList is null ? null : IndexMany(podList.Items, p => p.Metadata?.Labels, wanted),
            events,
            existingClaims);

        foreach (var instanceId in wanted)
        {
            var selector = KubernetesApiCalls.LabelSelector(
                new Dictionary<string, string> { [LabelSelector] = instanceId.ToString() });
            var refusal = await KubernetesCreationRefusalReader.ReadAsync(
                client, @namespace, selector, fleet.Deployments.GetValueOrDefault(instanceId), fleet.PodsOf(instanceId),
                _logger, ct).ConfigureAwait(false);
            raws[instanceId] = fleet.Project(instanceId, refusal);
        }

        return raws;
    }

    private static async Task<FleetObjects> ReadObjectsAsync(IKubernetes client, string @namespace, CancellationToken ct)
    {
        var deployments = await client.AppsV1.ListNamespacedDeploymentAsync(@namespace, labelSelector: LabelSelector, cancellationToken: ct)
            .ConfigureAwait(false);
        var daemonSets = await client.AppsV1.ListNamespacedDaemonSetAsync(@namespace, labelSelector: LabelSelector, cancellationToken: ct)
            .ConfigureAwait(false);
        return new FleetObjects(deployments, daemonSets);
    }

    private static Dictionary<Guid, T> IndexOne<T>(
        IList<T>? items, Func<T, IDictionary<string, string>?> labels, HashSet<Guid> wanted)
    {
        var indexed = new Dictionary<Guid, T>();
        foreach (var item in items ?? new List<T>())
        {
            if (KubernetesApiCalls.InstanceOf(labels(item)) is { } id && wanted.Contains(id))
            {
                indexed.TryAdd(id, item);
            }
        }

        return indexed;
    }

    private static Dictionary<Guid, IList<T>> IndexMany<T>(
        IList<T>? items, Func<T, IDictionary<string, string>?> labels, HashSet<Guid> wanted)
    {
        var indexed = new Dictionary<Guid, IList<T>>();
        foreach (var item in items ?? new List<T>())
        {
            if (KubernetesApiCalls.InstanceOf(labels(item)) is not { } id || !wanted.Contains(id))
            {
                continue;
            }

            if (!indexed.TryGetValue(id, out var group))
            {
                group = new List<T>();
                indexed[id] = group;
            }

            group.Add(item);
        }

        return indexed;
    }

    private sealed record FleetObjects(V1DeploymentList? Deployments, V1DaemonSetList? DaemonSets);

    private sealed record FleetLists(
        Dictionary<Guid, V1Deployment> Deployments,
        Dictionary<Guid, V1DaemonSet> DaemonSets,
        Dictionary<Guid, IList<V1Job>> Jobs,
        Dictionary<Guid, IList<V1Pod>>? Pods,
        Corev1EventList? Events,
        IReadOnlySet<string>? ExistingClaims)
    {
        public V1PodList? PodsOf(Guid instanceId)
            => Pods is null
                ? null
                : new V1PodList { Items = Pods.TryGetValue(instanceId, out var podItems) ? podItems : [] };

        public KubernetesWorkloadRaw Project(Guid instanceId, KubernetesCreationRefusal refusal)
        {
            Deployments.TryGetValue(instanceId, out var deployment);
            DaemonSets.TryGetValue(instanceId, out var daemonSet);
            var jobs = Jobs.TryGetValue(instanceId, out var jobItems)
                ? KubernetesWorkloadProjection.MapJobs(new V1JobList { Items = jobItems })
                : Array.Empty<KubernetesJobRaw>();

            if (deployment is null && daemonSet is null)
            {
                return KubernetesWorkloadProjection.NotFound(jobs);
            }

            return KubernetesWorkloadProjection.Build(
                deployment, daemonSet, PodsOf(instanceId), Events, jobs, podsRead: Pods is not null, ExistingClaims, refusal);
        }
    }
}
