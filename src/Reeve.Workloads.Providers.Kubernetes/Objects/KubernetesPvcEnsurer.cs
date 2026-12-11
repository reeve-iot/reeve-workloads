using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesPvcEnsurer
{
    private const string StorageKey = "storage";

    private readonly ILogger _logger;

    public KubernetesPvcEnsurer(ILogger logger)
    {
        _logger = logger;
    }

    public async Task EnsureAsync(IKubernetes client, string @namespace, V1PersistentVolumeClaim pvc, bool isAdoptedClaim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(pvc);

        var name = pvc.Metadata?.Name
            ?? throw new ArgumentException("PVC must have a name.", nameof(pvc));

        var existing = await ReadExistingAsync(client, @namespace, name, ct).ConfigureAwait(false);
        if (existing is null)
        {
            await CreateAsync(client, @namespace, pvc, name, isAdoptedClaim, ct).ConfigureAwait(false);
            return;
        }

        if (existing.Metadata?.DeletionTimestamp is not null)
        {
            throw new KubernetesPvcTerminatingException(name, @namespace);
        }

        if (!isAdoptedClaim && KubernetesPvcRecreatePolicy.Decide(pvc, existing) == KubernetesPvcAction.Recreate)
        {
            await DeleteUnboundForRecreateAsync(client, @namespace, existing, pvc, ct).ConfigureAwait(false);
            throw new KubernetesPvcTerminatingException(name, @namespace);
        }

        await RelabelAsync(client, @namespace, name, pvc.Metadata?.Labels, existing.Metadata?.Labels, ct).ConfigureAwait(false);
        await GrowAsync(client, @namespace, name, pvc, existing, ct).ConfigureAwait(false);
    }

    private static async Task<V1PersistentVolumeClaim?> ReadExistingAsync(
        IKubernetes client, string @namespace, string name, CancellationToken ct)
    {
        try
        {
            return await client.CoreV1.ReadNamespacedPersistentVolumeClaimAsync(name, @namespace, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task CreateAsync(
        IKubernetes client, string @namespace, V1PersistentVolumeClaim pvc, string name, bool isAdoptedClaim, CancellationToken ct)
    {
        if (isAdoptedClaim)
        {
            _logger.LogWarning(
                "Restore apply for adopted claim PVC {Pvc} in {Namespace} FAILED: the retained PVC does not exist (purged/never-existed) — refusing to create a FRESH EMPTY PVC while claiming a restore (fail-closed). The apply fails and the instance surfaces the reason.",
                name, @namespace);
            throw new InvalidOperationException(
                $"Restore binding requires the retained persistent volume claim '{name}' in '{@namespace}' to already exist, but it is absent " +
                "(it may have been purged, or never existed). Refusing to create a fresh empty volume for a restore — uninstall and reinstall without restoring, or select a different retained volume.");
        }

        await client.CoreV1.CreateNamespacedPersistentVolumeClaimAsync(pvc, @namespace, cancellationToken: ct)
            .ConfigureAwait(false);
    }

    private async Task RelabelAsync(
        IKubernetes client,
        string @namespace,
        string name,
        IDictionary<string, string>? identityLabels,
        IDictionary<string, string>? currentLabels,
        CancellationToken ct)
    {
        if (identityLabels is not { Count: > 0 } || !NeedsRelabel(identityLabels, currentLabels))
        {
            return;
        }

        var labelPatch = KubernetesMergePatches.Labels(identityLabels);
        try
        {
            await client.CoreV1.PatchNamespacedPersistentVolumeClaimAsync(labelPatch, name, @namespace, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not relabel adopted PVC {Pvc} in {Namespace} to the current instance — failing this apply so the reconciler RETRIES; the runtime stays down until the adopted PVC is relabelled (a label-based teardown must not miss it).",
                name, @namespace);
            throw new InvalidOperationException(
                $"Failed to relabel adopted PVC '{name}' in '{@namespace}' to the current instance (retried next reconcile pass).",
                ex);
        }
    }

    private static bool NeedsRelabel(IDictionary<string, string> identityLabels, IDictionary<string, string>? currentLabels) =>
        identityLabels.Any(kv =>
            currentLabels is null || !currentLabels.TryGetValue(kv.Key, out var cur) || !string.Equals(cur, kv.Value, StringComparison.Ordinal));

    private async Task GrowAsync(
        IKubernetes client, string @namespace, string name, V1PersistentVolumeClaim pvc, V1PersistentVolumeClaim existing, CancellationToken ct)
    {
        var desired = RequestedStorageBytes(pvc);
        var current = RequestedStorageBytes(existing);
        if (desired is not { } d || current is not { } c || d <= c)
        {
            return;
        }

        var resizePatch = KubernetesMergePatches.StorageRequest(DesiredStorageString(pvc));
        try
        {
            await client.CoreV1.PatchNamespacedPersistentVolumeClaimAsync(resizePatch, name, @namespace, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpOperationException ex) when (
            ex.Response?.StatusCode is HttpStatusCode.UnprocessableEntity
                or HttpStatusCode.Forbidden
                or HttpStatusCode.BadRequest)
        {
            _logger.PvcResizeRejected(name, @namespace, ex.Response?.StatusCode);
        }
    }

    private async Task DeleteUnboundForRecreateAsync(
        IKubernetes client, string @namespace, V1PersistentVolumeClaim existing, V1PersistentVolumeClaim desired, CancellationToken ct)
    {
        var name = existing.Metadata!.Name;
        _logger.LogWarning(
            "PVC {Pvc} in {Namespace} is unbound with storage class {CurrentClass}, but the current class is {DesiredClass}. Kubernetes cannot change a claim's class, so the claim (which holds no data) is deleted and created again once it is gone.",
            name, @namespace, existing.Spec?.StorageClassName ?? "(none)", desired.Spec?.StorageClassName);

        var options = new V1DeleteOptions
        {
            Preconditions = new V1Preconditions
            {
                Uid = existing.Metadata.Uid,
                ResourceVersion = existing.Metadata.ResourceVersion,
            },
        };
        try
        {
            await client.CoreV1
                .DeleteNamespacedPersistentVolumeClaimAsync(name, @namespace, body: options, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.Conflict)
        {
            throw new InvalidOperationException(
                $"Persistent volume claim '{name}' in '{@namespace}' changed after it was read as unbound (it may have bound); it is kept and read again next pass.",
                ex);
        }
    }

    private static long? RequestedStorageBytes(V1PersistentVolumeClaim pvc)
    {
        var requests = pvc.Spec?.Resources?.Requests;
        if (requests is not null && requests.TryGetValue(StorageKey, out var q) && q is not null)
        {
            try
            {
                return q.ToInt64();
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }

    private static string? DesiredStorageString(V1PersistentVolumeClaim pvc)
        => pvc.Spec?.Resources?.Requests is { } r && r.TryGetValue(StorageKey, out var q) ? q.ToString() : null;
}
