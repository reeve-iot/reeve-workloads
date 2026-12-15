using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Reeve.Workloads.Domain;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesWorkloadPatcher
{
    public static async Task ScaleDeploymentAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, int replicas, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);
        var deployments = await client.AppsV1.ListNamespacedDeploymentAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        var deployment = deployments?.Items?.FirstOrDefault();
        if (deployment is null)
        {
            return;
        }

        if (deployment.Spec?.Replicas == replicas)
        {
            return;
        }

        var scalePatch = KubernetesMergePatches.Replicas(replicas);

        await KubernetesApiCalls.IgnoreNotFound(() => client.AppsV1.PatchNamespacedDeploymentAsync(
            scalePatch, deployment.Metadata.Name, @namespace, fieldManager: KubernetesWorkloadProvider.FieldManager,
            cancellationToken: ct)).ConfigureAwait(false);
    }

    public static async Task SetDaemonSetSuspendedAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool suspended, string inst8, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);
        var daemonSets = await client.AppsV1.ListNamespacedDaemonSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        var daemonSet = daemonSets?.Items?.FirstOrDefault();
        if (daemonSet is null)
        {
            return;
        }

        var patch = KubernetesMergePatches.DaemonSetSuspend(WorkloadResourceNaming.SuspendSelectorKey(inst8), suspended);
        await KubernetesApiCalls.IgnoreNotFound(() => client.AppsV1.PatchNamespacedDaemonSetAsync(
            patch, daemonSet.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
    }

    public static async Task SetScanJobsSuspendedAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool suspended, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);
        var jobs = await client.BatchV1.ListNamespacedJobAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);

        var patch = KubernetesMergePatches.JobSuspend(suspended);

        foreach (var job in jobs?.Items ?? Enumerable.Empty<V1Job>())
        {
            if ((job.Status?.Succeeded ?? 0) >= 1 || (job.Status?.Failed ?? 0) >= 1)
            {
                continue;
            }

            if ((job.Spec?.Suspend ?? false) == suspended)
            {
                continue;
            }

            await KubernetesApiCalls.IgnoreNotFound(() => client.BatchV1.PatchNamespacedJobAsync(
                patch, job.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }
    }

    public static async Task PatchMetadataAsync(
        IKubernetes client, string @namespace, KubernetesObjectKind kind, string name,
        IReadOnlyDictionary<string, string> labelsToSet, IReadOnlyList<string> labelsToRemove,
        IReadOnlyList<string> annotationsToRemove, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(labelsToSet);
        ArgumentNullException.ThrowIfNull(labelsToRemove);
        ArgumentNullException.ThrowIfNull(annotationsToRemove);

        var patch = KubernetesMergePatches.Metadata(labelsToSet, labelsToRemove, annotationsToRemove);

        await KubernetesApiCalls.IgnoreNotFound(() => PatchByKindAsync(client, @namespace, kind, name, patch, ct)).ConfigureAwait(false);
    }

    private static async Task PatchByKindAsync(
        IKubernetes client, string @namespace, KubernetesObjectKind kind, string name, V1Patch patch, CancellationToken ct)
    {
        switch (kind)
        {
            case KubernetesObjectKind.Deployment:
                await client.AppsV1.PatchNamespacedDeploymentAsync(patch, name, @namespace, cancellationToken: ct).ConfigureAwait(false);
                break;
            case KubernetesObjectKind.DaemonSet:
                await client.AppsV1.PatchNamespacedDaemonSetAsync(patch, name, @namespace, cancellationToken: ct).ConfigureAwait(false);
                break;
            case KubernetesObjectKind.Service:
                await client.CoreV1.PatchNamespacedServiceAsync(patch, name, @namespace, cancellationToken: ct).ConfigureAwait(false);
                break;
            case KubernetesObjectKind.Secret:
                await client.CoreV1.PatchNamespacedSecretAsync(patch, name, @namespace, cancellationToken: ct).ConfigureAwait(false);
                break;
            case KubernetesObjectKind.PersistentVolumeClaim:
                await client.CoreV1.PatchNamespacedPersistentVolumeClaimAsync(patch, name, @namespace, cancellationToken: ct).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown object kind");
        }
    }
}
