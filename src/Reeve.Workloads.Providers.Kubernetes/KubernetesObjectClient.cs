using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Providers.Kubernetes.Objects;

namespace Reeve.Workloads.Providers.Kubernetes;

internal sealed class KubernetesObjectClient : IKubernetesObjectClient
{
    private readonly KubernetesServerSideApplier _applier;
    private readonly KubernetesPvcEnsurer _pvcs;
    private readonly KubernetesWorkloadReader _workloads;
    private readonly KubernetesFleetReader _fleet;
    private readonly KubernetesAdoptableResourceLister _adoptable;
    private readonly KubernetesNetworkAttachmentLister _networkAttachments;
    private readonly KubernetesObjectManifestReader _manifests;

    public KubernetesObjectClient(ILogger<KubernetesObjectClient> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _applier = new KubernetesServerSideApplier(logger);
        _pvcs = new KubernetesPvcEnsurer(logger);
        _workloads = new KubernetesWorkloadReader(logger);
        _fleet = new KubernetesFleetReader(logger);
        _adoptable = new KubernetesAdoptableResourceLister(logger);
        _networkAttachments = new KubernetesNetworkAttachmentLister(logger);
        _manifests = new KubernetesObjectManifestReader(logger);
    }

    public Task<KubernetesApplyOutcome> ServerSideApplyAsync(
        IKubernetes client,
        string @namespace,
        KubernetesObjectKind kind,
        string name,
        string manifestJson,
        string fieldManager,
        bool force,
        CancellationToken ct)
        => _applier.ApplyAsync(client, @namespace, kind, name, manifestJson, fieldManager, force, ct);

    public Task<IReadOnlyDictionary<string, string>> ReadSecretValuesAsync(
        IKubernetes client, string @namespace, string secretName, IReadOnlyCollection<string> keys, CancellationToken ct)
        => KubernetesSecretValues.ReadAsync(client, @namespace, secretName, keys, ct);

    public Task EnsurePvcAsync(IKubernetes client, string @namespace, V1PersistentVolumeClaim pvc, bool isAdoptedClaim, CancellationToken ct)
        => _pvcs.EnsureAsync(client, @namespace, pvc, isAdoptedClaim, ct);

    public Task<KubernetesWorkloadRaw?> ReadWorkloadAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, CancellationToken ct)
        => _workloads.ReadAsync(client, @namespace, selectorLabels, ct);

    public Task<IReadOnlyDictionary<Guid, KubernetesWorkloadRaw>> ReadWorkloadsAsync(
        IKubernetes client, string @namespace, IReadOnlyList<Guid> instanceIds, CancellationToken ct)
        => _fleet.ReadAsync(client, @namespace, instanceIds, ct);

    public Task DeleteWorkloadByLabelAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool retainPvc, CancellationToken ct)
        => KubernetesWorkloadTeardown.DeleteByLabelAsync(client, @namespace, selectorLabels, retainPvc, ct);

    public Task DeleteOtherWorkloadKindsAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, KubernetesObjectKind keptKind, CancellationToken ct)
        => KubernetesWorkloadTeardown.DeleteOtherKindsAsync(client, @namespace, selectorLabels, keptKind, ct);

    public Task DeleteUnrenderedServicesAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, IReadOnlyCollection<string> keptNames, CancellationToken ct)
        => KubernetesWorkloadTeardown.DeleteServicesExceptAsync(client, @namespace, selectorLabels, keptNames, ct);

    public Task DeleteScanJobsByLabelAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, string? exceptRunId, CancellationToken ct)
        => KubernetesWorkloadTeardown.DeleteScanJobsAsync(client, @namespace, selectorLabels, exceptRunId, ct);

    public Task ScaleDeploymentAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, int replicas, CancellationToken ct)
        => KubernetesWorkloadPatcher.ScaleDeploymentAsync(client, @namespace, selectorLabels, replicas, ct);

    public Task SetDaemonSetSuspendedAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool suspended, string inst8, CancellationToken ct)
        => KubernetesWorkloadPatcher.SetDaemonSetSuspendedAsync(client, @namespace, selectorLabels, suspended, inst8, ct);

    public Task SetScanJobsSuspendedAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> selectorLabels, bool suspended, CancellationToken ct)
        => KubernetesWorkloadPatcher.SetScanJobsSuspendedAsync(client, @namespace, selectorLabels, suspended, ct);

    public Task<IReadOnlyList<AdoptableResource>> ListAdoptableAsync(
        IKubernetes client, string @namespace, CancellationToken ct)
        => _adoptable.ListAsync(client, @namespace, ct);

    public Task<KubernetesReadyNodePartition> ListReadyNodesAsync(
        IKubernetes client,
        IReadOnlyDictionary<string, string> nodeEligibilitySelector,
        CancellationToken ct)
        => KubernetesReadyNodeLister.ListAsync(client, nodeEligibilitySelector, ct);

    public Task<KubernetesNetworkAttachmentListResult> ListNetworkAttachmentDefinitionsAsync(
        IKubernetes client,
        string @namespace,
        CancellationToken ct)
        => _networkAttachments.ListAsync(client, @namespace, ct);

    public Task PatchResourceMetadataAsync(
        IKubernetes client, string @namespace, KubernetesObjectKind kind, string name,
        IReadOnlyDictionary<string, string> labelsToSet, IReadOnlyList<string> labelsToRemove,
        IReadOnlyList<string> annotationsToRemove, CancellationToken ct)
        => KubernetesWorkloadPatcher.PatchMetadataAsync(
            client, @namespace, kind, name, labelsToSet, labelsToRemove, annotationsToRemove, ct);

    public Task<string?> ReadObjectManifestAsync(
        IKubernetes client, string @namespace, KubernetesObjectKind kind, string name, CancellationToken ct)
        => _manifests.ReadAsync(client, @namespace, kind, name, ct);

    public IAsyncEnumerable<WorkloadWatchEvent> WatchWorkloadsAsync(
        IKubernetes client,
        string @namespace,
        string labelSelector,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        return KubernetesWorkloadWatch.StreamAsync(client, @namespace, labelSelector, ct);
    }
}
