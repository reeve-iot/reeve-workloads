using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesServerSideApplier
{
    private readonly ILogger _logger;

    public KubernetesServerSideApplier(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<KubernetesApplyOutcome> ApplyAsync(
        IKubernetes client,
        string @namespace,
        KubernetesObjectKind kind,
        string name,
        string manifestJson,
        string fieldManager,
        bool force,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        var patch = new V1Patch(manifestJson, V1Patch.PatchType.ApplyPatch);

        try
        {
            var applied = await PatchAsync(client, @namespace, kind, name, patch, fieldManager, force, ct).ConfigureAwait(false);
            return applied ? KubernetesApplyOutcome.Ok() : KubernetesApplyOutcome.ErrorOutcome($"unknown object kind {kind}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.Conflict
            && !force
            && KubernetesApplyErrors.ConflictsOnlyWith(ex.Response?.Content, fieldManager))
        {
            _logger.LogInformation(
                "SSA of {Kind} {Name} in {Namespace} conflicts only with this manager's own update (a suspend or resume scale); taking the fields back.",
                kind, name, @namespace);
            return await ApplyAsync(client, @namespace, kind, name, manifestJson, fieldManager, force: true, ct).ConfigureAwait(false);
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.Conflict)
        {
            var manager = KubernetesApplyErrors.ConflictingFieldManager(ex.Response?.Content);
            _logger.LogWarning(
                "SSA 409 conflict applying {Kind} {Name} in {Namespace}: owned by field manager {Manager}.",
                kind, name, @namespace, manager ?? "unknown");
            return KubernetesApplyOutcome.Conflict(manager);
        }
        catch (HttpOperationException ex)
        {
            return Failed(ex, kind, name, @namespace);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "SSA of {Kind} {Name} in {Namespace} could not reach the API server.", kind, name, @namespace);
            return KubernetesApplyOutcome.UnreachableOutcome(ex.Message);
        }
    }

    private KubernetesApplyOutcome Failed(HttpOperationException ex, KubernetesObjectKind kind, string name, string @namespace)
    {
        var message = ex.Response?.Content is { Length: > 0 } body ? KubernetesApplyErrors.Summarize(body) : ex.Message;
        var status = ex.Response?.StatusCode;

        if (KubernetesApplyErrors.IsPermanentRejection(status))
        {
            _logger.LogWarning(ex,
                "SSA of {Kind} {Name} in {Namespace} was REJECTED ({Status}) — the spec cannot apply as written: {Message}",
                kind, name, @namespace, (int)status!.Value, message);
            return KubernetesApplyOutcome.RejectedOutcome(message);
        }

        _logger.LogWarning(ex, "SSA of {Kind} {Name} in {Namespace} failed: {Message}", kind, name, @namespace, message);
        return KubernetesApplyOutcome.ErrorOutcome(message);
    }

    private static async Task<bool> PatchAsync(
        IKubernetes client,
        string @namespace,
        KubernetesObjectKind kind,
        string name,
        V1Patch patch,
        string fieldManager,
        bool force,
        CancellationToken ct)
    {
        switch (kind)
        {
            case KubernetesObjectKind.Deployment:
                await client.AppsV1.PatchNamespacedDeploymentAsync(
                    patch, name, @namespace, fieldManager: fieldManager, force: force, cancellationToken: ct)
                    .ConfigureAwait(false);
                return true;
            case KubernetesObjectKind.DaemonSet:
                await client.AppsV1.PatchNamespacedDaemonSetAsync(
                    patch, name, @namespace, fieldManager: fieldManager, force: force, cancellationToken: ct)
                    .ConfigureAwait(false);
                return true;
            case KubernetesObjectKind.Service:
                await client.CoreV1.PatchNamespacedServiceAsync(
                    patch, name, @namespace, fieldManager: fieldManager, force: force, cancellationToken: ct)
                    .ConfigureAwait(false);
                return true;
            case KubernetesObjectKind.Secret:
                await client.CoreV1.PatchNamespacedSecretAsync(
                    patch, name, @namespace, fieldManager: fieldManager, force: force, cancellationToken: ct)
                    .ConfigureAwait(false);
                return true;
            case KubernetesObjectKind.Job:
                await client.BatchV1.PatchNamespacedJobAsync(
                    patch, name, @namespace, fieldManager: fieldManager, force: force, cancellationToken: ct)
                    .ConfigureAwait(false);
                return true;
            default:
                return false;
        }
    }
}
