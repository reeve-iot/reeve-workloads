using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Domain;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesAdoptableResourceLister
{
    private readonly ILogger _logger;

    public KubernetesAdoptableResourceLister(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<IReadOnlyList<AdoptableResource>> ListAsync(IKubernetes client, string @namespace, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        var labelSelector = $"{WorkloadResourceLabels.InstanceLabelKey}";

        try
        {
            var deployments = await client.AppsV1.ListNamespacedDeploymentAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
            var daemonSets = await client.AppsV1.ListNamespacedDaemonSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
            var services = await client.CoreV1.ListNamespacedServiceAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
            var pvcs = await client.CoreV1.ListNamespacedPersistentVolumeClaimAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);

            var results = new List<AdoptableResource>();

            foreach (var d in deployments?.Items ?? Enumerable.Empty<V1Deployment>())
            {
                results.Add(Project(
                    AdoptableResourceKind.Deployment, d.Metadata,
                    FirstContainerImage(d.Spec?.Template?.Spec?.Containers)));
            }

            foreach (var ds in daemonSets?.Items ?? Enumerable.Empty<V1DaemonSet>())
            {
                results.Add(Project(
                    AdoptableResourceKind.DaemonSet, ds.Metadata,
                    FirstContainerImage(ds.Spec?.Template?.Spec?.Containers)));
            }

            foreach (var s in services?.Items ?? Enumerable.Empty<V1Service>())
            {
                results.Add(Project(AdoptableResourceKind.Service, s.Metadata, image: null));
            }

            foreach (var pvc in pvcs?.Items ?? Enumerable.Empty<V1PersistentVolumeClaim>())
            {
                results.Add(Project(AdoptableResourceKind.PersistentVolumeClaim, pvc.Metadata, image: null) with
                {
                    StorageRequest = StorageRequestOf(pvc),
                });
            }

            return results;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.AdoptableResourceListFailed(ex, @namespace);
            return Array.Empty<AdoptableResource>();
        }
    }

    private static AdoptableResource Project(
        AdoptableResourceKind kind, V1ObjectMeta? metadata, string? image)
        => new()
        {
            Kind = kind,
            Name = metadata?.Name ?? string.Empty,
            Image = image,
            IsBeingDeleted = metadata?.DeletionTimestamp is not null,
            Labels = ToOrdinalDictionary(metadata?.Labels),
            Annotations = ToOrdinalDictionary(metadata?.Annotations),
        };

    private static string? StorageRequestOf(V1PersistentVolumeClaim pvc)
        => pvc.Spec?.Resources?.Requests is { } requests && requests.TryGetValue("storage", out var quantity)
            ? quantity?.ToString()
            : null;

    private static string? FirstContainerImage(IList<V1Container>? containers)
        => containers is { Count: > 0 } ? containers[0].Image : null;

    private static Dictionary<string, string> ToOrdinalDictionary(IDictionary<string, string>? source)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is not null)
        {
            foreach (var kv in source)
            {
                if (kv.Value is not null)
                {
                    result[kv.Key] = kv.Value;
                }
            }
        }

        return result;
    }
}
