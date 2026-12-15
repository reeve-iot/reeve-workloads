using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Reeve.Workloads.Abstractions.Domain;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesWorkloadTeardown
{
    public static async Task DeleteByLabelAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool retainPvc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);

        await DeleteDeploymentsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
        await DeleteDaemonSetsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
        await DeleteJobsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);

        var services = await client.CoreV1.ListNamespacedServiceAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var s in services?.Items ?? Enumerable.Empty<V1Service>())
        {
            await KubernetesApiCalls.IgnoreNotFound(() => client.CoreV1.DeleteNamespacedServiceAsync(s.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }

        var secrets = await client.CoreV1.ListNamespacedSecretAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var sec in secrets?.Items ?? Enumerable.Empty<V1Secret>())
        {
            await KubernetesApiCalls.IgnoreNotFound(() => client.CoreV1.DeleteNamespacedSecretAsync(sec.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }

        if (!retainPvc)
        {
            var pvcs = await client.CoreV1.ListNamespacedPersistentVolumeClaimAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
            foreach (var pvc in pvcs?.Items ?? Enumerable.Empty<V1PersistentVolumeClaim>())
            {
                await KubernetesApiCalls.IgnoreNotFound(() => client.CoreV1.DeleteNamespacedPersistentVolumeClaimAsync(pvc.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
            }
        }
    }

    public static async Task DeleteOtherKindsAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, KubernetesObjectKind keptKind, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);

        if (keptKind != KubernetesObjectKind.Deployment)
        {
            await DeleteDeploymentsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
        }

        if (keptKind != KubernetesObjectKind.DaemonSet)
        {
            await DeleteDaemonSetsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
        }

        if (keptKind != KubernetesObjectKind.Job)
        {
            await DeleteJobsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
        }
    }

    public static async Task DeleteServicesExceptAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, IReadOnlyCollection<string> keptNames, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);
        ArgumentNullException.ThrowIfNull(keptNames);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);
        var services = await client.CoreV1.ListNamespacedServiceAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var s in services?.Items ?? Enumerable.Empty<V1Service>())
        {
            var name = s.Metadata?.Name;
            if (name is null || keptNames.Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            await KubernetesApiCalls.IgnoreNotFound(() => client.CoreV1.DeleteNamespacedServiceAsync(name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }
    }

    public static async Task DeleteScanJobsAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, string? exceptRunId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(selectorLabels);

        var labelSelector = KubernetesApiCalls.LabelSelector(selectorLabels);
        if (!string.IsNullOrEmpty(exceptRunId))
        {
            labelSelector = $"{labelSelector},{WorkloadResourceLabels.ScanRunLabelKey} notin ({exceptRunId})";
        }

        await DeleteJobsAsync(client, @namespace, labelSelector, ct).ConfigureAwait(false);
    }

    private static async Task DeleteDeploymentsAsync(IKubernetes client, string @namespace, string labelSelector, CancellationToken ct)
    {
        var deployments = await client.AppsV1.ListNamespacedDeploymentAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var d in deployments?.Items ?? Enumerable.Empty<V1Deployment>())
        {
            await KubernetesApiCalls.IgnoreNotFound(() => client.AppsV1.DeleteNamespacedDeploymentAsync(d.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }
    }

    private static async Task DeleteDaemonSetsAsync(IKubernetes client, string @namespace, string labelSelector, CancellationToken ct)
    {
        var daemonSets = await client.AppsV1.ListNamespacedDaemonSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var ds in daemonSets?.Items ?? Enumerable.Empty<V1DaemonSet>())
        {
            await KubernetesApiCalls.IgnoreNotFound(() => client.AppsV1.DeleteNamespacedDaemonSetAsync(ds.Metadata.Name, @namespace, cancellationToken: ct)).ConfigureAwait(false);
        }
    }

    private static async Task DeleteJobsAsync(IKubernetes client, string @namespace, string labelSelector, CancellationToken ct)
    {
        var jobs = await client.BatchV1.ListNamespacedJobAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        foreach (var job in jobs?.Items ?? Enumerable.Empty<V1Job>())
        {
            await KubernetesApiCalls.IgnoreNotFound(() => client.BatchV1.DeleteNamespacedJobAsync(
                job.Metadata.Name, @namespace, propagationPolicy: KubernetesApiCalls.BackgroundPropagation, cancellationToken: ct)).ConfigureAwait(false);
        }
    }
}
