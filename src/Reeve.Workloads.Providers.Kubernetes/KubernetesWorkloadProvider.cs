using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Network;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;

namespace Reeve.Workloads.Providers.Kubernetes;

internal sealed class KubernetesWorkloadProvider : IWorkloadProvider
{
    private const string SuspendOperation = "Suspend";
    private const string ResumeOperation = "Resume";
    public const string FieldManager = "reeve-workloads";

    private const string AutoImagePullSecretSuffix = "-imagepull";

    private const string DockerConfigJsonKey = ".dockerconfigjson";

    private readonly IKubernetesClientFactory _clientFactory;
    private readonly IKubernetesObjectClient _objectClient;
    private readonly KubernetesWorkloadRenderer _renderer;
    private readonly UnsupportedPodPatchApplier _patchApplier;
    private readonly KubernetesPatchRevalidator _patchRevalidator;
    private readonly IKubernetesLogReader _logReader;
    private readonly IKubernetesClusterInspector _clusterInspector;
    private readonly KubernetesWorkloadPreflightChecker _preflightChecker;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly KubernetesNamespaceResolver _namespaceResolver;
    private readonly ILogger<KubernetesWorkloadProvider> _logger;

    public KubernetesWorkloadProvider(
        IKubernetesClientFactory clientFactory,
        IKubernetesObjectClient objectClient,
        KubernetesWorkloadRenderer renderer,
        UnsupportedPodPatchApplier patchApplier,
        KubernetesPatchRevalidator patchRevalidator,
        IKubernetesLogReader logReader,
        IKubernetesClusterInspector clusterInspector,
        KubernetesWorkloadPreflightChecker preflightChecker,
        IServiceScopeFactory scopeFactory,
        KubernetesNamespaceResolver namespaceResolver,
        ILogger<KubernetesWorkloadProvider> logger)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _objectClient = objectClient ?? throw new ArgumentNullException(nameof(objectClient));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _patchApplier = patchApplier ?? throw new ArgumentNullException(nameof(patchApplier));
        _patchRevalidator = patchRevalidator ?? throw new ArgumentNullException(nameof(patchRevalidator));
        _logReader = logReader ?? throw new ArgumentNullException(nameof(logReader));
        _clusterInspector = clusterInspector ?? throw new ArgumentNullException(nameof(clusterInspector));
        _preflightChecker = preflightChecker ?? throw new ArgumentNullException(nameof(preflightChecker));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _namespaceResolver = namespaceResolver ?? throw new ArgumentNullException(nameof(namespaceResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public WorkloadProviderDescriptor Descriptor => KubernetesProvider.Descriptor;

    public async Task<WorkloadApplyResult> ApplyAsync(
        WorkloadDesiredSpec spec,
        IProgress<WorkloadApplyProgress>? progress,
        CancellationToken cancellationToken = default,
        bool forceConflicts = false)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, "workloads namespace not configured");
        }

        var credentials = WorkloadSpecCredentials.Of(spec);
        if (credentials.Refusal is { } credentialReject)
        {
            _logger.LogError("Apply of instance {InstanceId} refused: {Reason}", spec.InstanceId, credentialReject);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, credentialReject);
        }

        var run = new ApplyRun(spec, settings, ns, credentials, forceConflicts);

        if (await ConnectAsync(run, cancellationToken).ConfigureAwait(false) is { } connectFailure)
        {
            return connectFailure;
        }

        await ResolveAutoPullCredentialAsync(run, cancellationToken).ConfigureAwait(false);

        if (Render(run) is { } renderFailure)
        {
            return renderFailure;
        }

        if (ApplyUnsupportedPodPatch(run) is { } patchFailure)
        {
            return patchFailure;
        }

        if (await FillResourceDefaultsAsync(run, cancellationToken).ConfigureAwait(false) is { } quotaFailure)
        {
            return quotaFailure;
        }

        if (await ResolveCredentialsAsync(run, cancellationToken).ConfigureAwait(false) is { } credentialFailure)
        {
            return credentialFailure;
        }

        FillSecret(run);

        if (await ApplySecretsAsync(run, cancellationToken).ConfigureAwait(false) is { } secretFailure)
        {
            return secretFailure;
        }

        if (await EnsureClaimsAsync(run, cancellationToken).ConfigureAwait(false) is { } claimFailure)
        {
            return claimFailure;
        }

        if (await DeleteOtherWorkloadKindsAsync(run, cancellationToken).ConfigureAwait(false) is { } kindFailure)
        {
            return kindFailure;
        }

        if (await ApplyWorkloadObjectsAsync(run, cancellationToken).ConfigureAwait(false) is { } objectFailure)
        {
            return objectFailure;
        }

        if (await ApplyScanJobsAsync(run, cancellationToken).ConfigureAwait(false) is { } jobFailure)
        {
            return jobFailure;
        }

        if (run.TerminatingClaims.Count > 0)
        {
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable,
                $"persistent volume claim(s) {string.Join(", ", run.TerminatingClaims.Select(n => $"'{n}'"))}: still being deleted (Terminating); the apply retries next pass and ensures the claim once the deletion completes");
        }

        return WorkloadApplyResult.Applied(run.Spec.SpecHash) with { Degradations = run.Degradations };
    }

    private async Task<WorkloadApplyResult?> ConnectAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        try
        {
            run.Client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Apply of instance {InstanceId} could not build the API client.", run.Spec.InstanceId);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable, "could not reach the Kubernetes API server");
        }
    }

    private async Task ResolveAutoPullCredentialAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(run.Settings.ImagePullSecretName))
        {
            return;
        }

        run.AutoPullCredential = await ResolveImagePullFallbackAsync(run.Spec.Image, cancellationToken).ConfigureAwait(false);
        if (run.AutoPullCredential is not null)
        {
            run.AutoPullSecretName = run.Spec.SecretName + AutoImagePullSecretSuffix;
        }
    }

    private WorkloadApplyResult? Render(ApplyRun run)
    {
        try
        {
            run.Rendered = _renderer.Render(
                run.Spec,
                new KubernetesRenderContext
                {
                    Namespace = run.Namespace,
                    ImagePullSecretName = run.Settings.ImagePullSecretName,
                    DefaultStorageClassName = run.Settings.DefaultStorageClassName,
                    AutoImagePullSecretName = run.AutoPullSecretName,
                },
                run.Spec.ScanReadyNodeNames,
                run.Spec.PendingScanRunId);
            return null;
        }
        catch (WorkloadResourceRenderException ex)
        {
            _logger.LogError(ex, "Apply of instance {InstanceId} refused: {Reason}", run.Spec.InstanceId, ex.Message);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, ex.Message);
        }
    }

    private WorkloadApplyResult? ApplyUnsupportedPodPatch(ApplyRun run)
    {
        if (run.Spec.UnsupportedPodPatch is not { } patch)
        {
            return null;
        }

        if (!run.Settings.AllowUnsupportedOverrides)
        {
            run.Degradations.Add(KubernetesDegradations.PodPatchNotAllowed());
            return null;
        }

        RenderedKubernetesObjects patched;
        try
        {
            patched = _patchApplier.Apply(run.Rendered, patch.PatchJson);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return WorkloadApplyResult.Failed(
                WorkloadApplyReason.Rejected,
                $"unsupportedPodPatch could not be applied: {ex.Message}");
        }

        var violations = _patchRevalidator.Validate(run.Spec, patched);
        if (violations.Count > 0)
        {
            run.Degradations.Add(KubernetesDegradations.PodPatchEscalates(violations));
            return null;
        }

        run.Rendered = patched;
        return null;
    }

    private async Task<WorkloadApplyResult?> FillResourceDefaultsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        NamespaceResourceConstraints? constraints;
        try
        {
            constraints = await _clusterInspector
                .ReadResourceConstraintsAsync(run.Client, run.Namespace, cancellationToken)
                .ConfigureAwait(false);
            if (constraints is { Quotas.Count: > 0 })
            {
                constraints = constraints with
                {
                    OwnUsage = await _clusterInspector
                        .ReadOwnResourceUsageAsync(
                            run.Client, run.Namespace, KubernetesWorkloadRenderer.InstanceSelector(run.Spec).AsReadOnly(), cancellationToken)
                        .ConfigureAwait(false),
                };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the namespace resource quotas failed for instance {InstanceId}; applying without defaults.", run.Spec.InstanceId);
            return null;
        }

        if (constraints is null)
        {
            return null;
        }

        var decision = KubernetesResourceFill.Decide(run.Spec.Resources, KubernetesResourceFill.PodSharesOf(run.Spec), constraints);
        if (decision.Refusal is { } refusal)
        {
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, refusal);
        }

        KubernetesResourceFill.Apply(run.Rendered, decision);
        if (decision.Degradation is { } degradation)
        {
            run.Degradations.Add(degradation);
        }

        return null;
    }

    private async Task<WorkloadApplyResult?> ResolveCredentialsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var credentials = run.Credentials;
        var spec = run.Spec;

        IReadOnlyDictionary<string, string> held;
        try
        {
            held = credentials.Credentials.Count == 0
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : await _objectClient
                    .ReadSecretValuesAsync(run.Client, run.Namespace, spec.SecretName, credentials.Names, cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reading the existing workload credentials failed for instance {InstanceId}; not minting.", spec.InstanceId);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable, "could not read the workload's existing credentials");
        }

        if (credentials.Credentials.Count == 0)
        {
            return null;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            run.Resolved = await credentials
                .ResolveAsync(scope.ServiceProvider.GetRequiredService<IWorkloadCredentialPort>(), spec.InstanceId, held, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Resolving the workload credentials failed for instance {InstanceId}.", spec.InstanceId);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Error, "could not resolve the workload's credentials");
        }
    }

    private static void FillSecret(ApplyRun run)
    {
        var rendered = run.Rendered;
        rendered.Secret.StringData ??= new System.Collections.Generic.Dictionary<string, string>();
        foreach (var credential in run.Credentials.Credentials)
        {
            foreach (var name in credential.Names)
            {
                rendered.Secret.StringData[name] = run.Resolved.GetValueOrDefault(credential.CredentialId, string.Empty);
            }
        }

        if (WorkloadSpecCredentials.Digest(run.Resolved) is { } credentialDigest
            && (rendered.Deployment?.Spec?.Template ?? rendered.DaemonSet?.Spec?.Template) is { } template)
        {
            template.Metadata ??= new k8s.Models.V1ObjectMeta();
            template.Metadata.Annotations ??= new System.Collections.Generic.Dictionary<string, string>();
            template.Metadata.Annotations[KubernetesWorkloadRenderer.CredentialDigestAnnotationKey] = credentialDigest;
        }

        foreach (var kv in run.Spec.SecretMaterial)
        {
            rendered.Secret.StringData[kv.Key] = kv.Value;
        }
    }

    private async Task<WorkloadApplyResult?> ApplySecretsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var rendered = run.Rendered;
        var secretName = rendered.Secret.Metadata?.Name ?? run.Spec.SecretName;
        if (await ApplyObjectAsync(run, KubernetesObjectKind.Secret, secretName, rendered.Secret, cancellationToken)
                .ConfigureAwait(false) is { } secretFail)
        {
            return secretFail;
        }

        if (rendered.ImagePullSecret is not { } pullSecret || run.AutoPullCredential is not { } autoPullCredential)
        {
            return null;
        }

        pullSecret.StringData ??= new System.Collections.Generic.Dictionary<string, string>();
        pullSecret.StringData[DockerConfigJsonKey] =
            BuildDockerConfigJson(autoPullCredential.HostPattern, autoPullCredential.Username, autoPullCredential.Token);

        var pullSecretName = pullSecret.Metadata?.Name ?? run.AutoPullSecretName!;
        return await ApplyObjectAsync(run, KubernetesObjectKind.Secret, pullSecretName, pullSecret, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<WorkloadApplyResult?> EnsureClaimsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var adoptedClaimNames = run.Spec.Volumes
            .Where(v => v.ExistingClaim && !string.IsNullOrWhiteSpace(v.ResourceName))
            .Select(v => v.ResourceName.Trim())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var pvc in run.Rendered.PersistentVolumeClaims)
        {
            var isAdoptedClaim = pvc.Metadata?.Name is { Length: > 0 } pvcName && adoptedClaimNames.Contains(pvcName);
            try
            {
                await _objectClient.EnsurePvcAsync(run.Client, run.Namespace, pvc, isAdoptedClaim, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (KubernetesPvcTerminatingException ex)
            {
                _logger.PvcTerminating(ex.ClaimName, run.Spec.InstanceId);
                run.TerminatingClaims.Add(ex.ClaimName);
            }
            catch (InvalidOperationException ex) when (isAdoptedClaim)
            {
                _logger.LogWarning(ex,
                    "Restore apply for instance {InstanceId} FAILED: adopted claim PVC {Pvc} does not exist (fail-closed).",
                    run.Spec.InstanceId, pvc.Metadata?.Name);
                return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, ex.Message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Ensuring PVC {Pvc} failed for instance {InstanceId}.",
                    pvc.Metadata?.Name, run.Spec.InstanceId);
                return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable,
                    $"could not ensure persistent volume claim '{pvc.Metadata?.Name}'");
            }
        }

        return null;
    }

    private async Task<WorkloadApplyResult?> DeleteOtherWorkloadKindsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var rendered = run.Rendered;
        var keptKind = rendered.Deployment is not null ? KubernetesObjectKind.Deployment
            : rendered.DaemonSet is not null ? KubernetesObjectKind.DaemonSet
            : KubernetesObjectKind.Job;
        try
        {
            await _objectClient
                .DeleteOtherWorkloadKindsAsync(
                    run.Client, run.Namespace, KubernetesWorkloadRenderer.InstanceSelector(run.Spec).AsReadOnly(), keptKind, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Removing the objects of a previous workload kind failed for instance {InstanceId}.", run.Spec.InstanceId);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable,
                "could not remove this workload's objects of its previous kind (Deployment, DaemonSet or scan Jobs)");
        }
    }

    private async Task<WorkloadApplyResult?> ApplyWorkloadObjectsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var rendered = run.Rendered;
        var resourceName = run.Spec.ResourceName;
        if (rendered.Deployment is { } deployment)
        {
            if (await ApplyObjectAsync(run, KubernetesObjectKind.Deployment, deployment.Metadata?.Name ?? resourceName, deployment, cancellationToken)
                    .ConfigureAwait(false) is { } deploymentFail)
            {
                return deploymentFail;
            }
        }
        else if (rendered.DaemonSet is { } daemonSet)
        {
            if (await ApplyObjectAsync(run, KubernetesObjectKind.DaemonSet, daemonSet.Metadata?.Name ?? resourceName, daemonSet, cancellationToken)
                    .ConfigureAwait(false) is { } daemonSetFail)
            {
                return daemonSetFail;
            }
        }

        var services = new[] { rendered.Service, rendered.ExternalService }.OfType<k8s.Models.V1Service>().ToList();
        foreach (var service in services)
        {
            if (await ApplyObjectAsync(run, KubernetesObjectKind.Service, service.Metadata?.Name ?? resourceName, service, cancellationToken)
                    .ConfigureAwait(false) is { } serviceFail)
            {
                return serviceFail;
            }
        }

        return await DeleteUnrenderedServicesAsync(run, services.Select(s => s.Metadata?.Name ?? resourceName).ToList(), cancellationToken)
            .ConfigureAwait(false);
    }

    private static Dictionary<string, string> OwnedServiceSelector(WorkloadDesiredSpec spec)
    {
        var selector = new Dictionary<string, string>(KubernetesWorkloadRenderer.InstanceSelector(spec), StringComparer.Ordinal);
        if (spec.Labels.TryGetValue(WorkloadResourceLabels.InstallationLabelKey, out var installation))
        {
            selector[WorkloadResourceLabels.InstallationLabelKey] = installation;
        }

        return selector;
    }

    private async Task<WorkloadApplyResult?> DeleteUnrenderedServicesAsync(
        ApplyRun run, IReadOnlyCollection<string> keptNames, CancellationToken cancellationToken)
    {
        try
        {
            await _objectClient
                .DeleteUnrenderedServicesAsync(
                    run.Client, run.Namespace, OwnedServiceSelector(run.Spec), keptNames, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Removing the Services this workload no longer renders failed for instance {InstanceId}.", run.Spec.InstanceId);
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable,
                "could not remove the Services this workload no longer publishes");
        }
    }

    private async Task<WorkloadApplyResult?> ApplyScanJobsAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        var spec = run.Spec;
        if (spec.Kind != WorkloadKind.ScanPerNode || string.IsNullOrEmpty(spec.PendingScanRunId))
        {
            return null;
        }

        var currentRunLabel = WorkloadResourceNaming.ScanRunLabelValue(spec.PendingScanRunId);
        await _objectClient
            .DeleteScanJobsByLabelAsync(
                run.Client, run.Namespace, KubernetesWorkloadRenderer.InstanceSelector(spec).AsReadOnly(), currentRunLabel, cancellationToken)
            .ConfigureAwait(false);

        foreach (var job in run.Rendered.Jobs)
        {
            if (await ApplyObjectAsync(run, KubernetesObjectKind.Job, job.Metadata?.Name ?? spec.ResourceName, job, cancellationToken)
                    .ConfigureAwait(false) is { } fail)
            {
                return fail;
            }
        }

        return null;
    }

    private async Task<WorkloadApplyResult?> ApplyObjectAsync(
        ApplyRun run, KubernetesObjectKind kind, string name, object manifest, CancellationToken cancellationToken)
    {
        var outcome = await _objectClient
            .ServerSideApplyAsync(run.Client, run.Namespace, kind, name,
                KubernetesJson.Serialize(manifest), FieldManager, force: run.ForceConflicts, cancellationToken)
            .ConfigureAwait(false);
        return MapNonSuccess(outcome);
    }

    private sealed class ApplyRun(
        WorkloadDesiredSpec spec,
        KubernetesProviderSettings settings,
        string @namespace,
        WorkloadSpecCredentials credentials,
        bool forceConflicts)
    {
        public WorkloadDesiredSpec Spec { get; } = spec;

        public KubernetesProviderSettings Settings { get; } = settings;

        public string Namespace { get; } = @namespace;

        public WorkloadSpecCredentials Credentials { get; } = credentials;

        public bool ForceConflicts { get; } = forceConflicts;

        public IKubernetes Client { get; set; } = null!;

        public RenderedKubernetesObjects Rendered { get; set; } = null!;

        public RegistryCredential? AutoPullCredential { get; set; }

        public string? AutoPullSecretName { get; set; }

        public IReadOnlyDictionary<string, string> Resolved { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public List<string> TerminatingClaims { get; } = [];

        public List<WorkloadFeatureDegradation> Degradations { get; } = [];
    }

    public async Task TeardownAsync(WorkloadRef reference, bool retainVolumes, CancellationToken cancellationToken = default)
    {
        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            throw new InvalidOperationException(
                $"Teardown of instance {reference.InstanceId} cannot run: the workloads namespace is not configured.");
        }

        var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
        await _objectClient
            .DeleteWorkloadByLabelAsync(client, ns, reference.InstanceSelectorLabels, retainPvc: retainVolumes, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task SuspendAsync(WorkloadRef reference, CancellationToken cancellationToken = default)
        => SetSuspendedAsync(reference, suspended: true, cancellationToken);

    public Task ResumeAsync(WorkloadRef reference, CancellationToken cancellationToken = default)
        => SetSuspendedAsync(reference, suspended: false, cancellationToken);

    private async Task SetSuspendedAsync(WorkloadRef reference, bool suspended, CancellationToken cancellationToken)
    {
        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        var operation = suspended ? SuspendOperation : ResumeOperation;
        if (string.IsNullOrWhiteSpace(ns))
        {
            _logger.LogWarning("{Op} of instance {InstanceId} skipped — workloads namespace not configured.",
                operation, reference.InstanceId);
            return;
        }

        try
        {
            var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);

            var raw = await _objectClient
                .ReadWorkloadAsync(client, ns, reference.InstanceSelectorLabels, cancellationToken)
                .ConfigureAwait(false);

            await ApplySuspendedAsync(client, ns, reference, suspended, raw, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Op} of instance {InstanceId} failed (will retry).", operation, reference.InstanceId);
        }
    }

    private async Task ApplySuspendedAsync(
        IKubernetes client,
        string ns,
        WorkloadRef reference,
        bool suspended,
        KubernetesWorkloadRaw? raw,
        CancellationToken cancellationToken)
    {
        if (raw is null)
        {
            _logger.WorkloadProviderUnreachable(suspended ? SuspendOperation : ResumeOperation, reference.InstanceId);
            return;
        }

        if (raw is { Found: false, Jobs.Count: > 0 })
        {
            await _objectClient
                .SetScanJobsSuspendedAsync(client, ns, reference.InstanceSelectorLabels, suspended, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!raw.Found)
        {
            _logger.WorkloadObjectNotFound(suspended ? SuspendOperation : ResumeOperation, reference.InstanceId);
            return;
        }

        if (string.Equals(raw.Kind, "DaemonSet", StringComparison.Ordinal))
        {
            await _objectClient
                .SetDaemonSetSuspendedAsync(client, ns, reference.InstanceSelectorLabels, suspended, reference.Inst8, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await _objectClient
                .ScaleDeploymentAsync(client, ns, reference.InstanceSelectorLabels, suspended ? 0 : raw.RenderedReplicas ?? 1, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<WorkloadStatus> GetStatusAsync(WorkloadRef reference, CancellationToken cancellationToken = default)
    {
        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Unknown,
                ProviderReady = false,
                Message = "workloads namespace not configured",
            };
        }

        KubernetesWorkloadRaw? raw;
        try
        {
            var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            raw = await _objectClient
                .ReadWorkloadAsync(client, ns, reference.InstanceSelectorLabels, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.GetStatusFailed(ex, reference.InstanceId);
            raw = null;
        }

        return KubernetesStatusMapper.Map(raw);
    }

    public async Task<IReadOnlyDictionary<WorkloadRef, WorkloadStatus>> GetStatusesAsync(
        IReadOnlyList<WorkloadRef> references, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);

        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            return AllUnknown(references, "workloads namespace not configured");
        }

        IReadOnlyDictionary<Guid, KubernetesWorkloadRaw> raws;
        try
        {
            var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            raws = await _objectClient
                .ReadWorkloadsAsync(client, ns, references.Select(r => r.InstanceId).ToList(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.FleetGetStatusFailed(ex, references.Count);
            return AllUnknown(references, "kubernetes API server unreachable — workload status is unknown.");
        }

        var statuses = new Dictionary<WorkloadRef, WorkloadStatus>(references.Count);
        foreach (var reference in references)
        {
            statuses[reference] = KubernetesStatusMapper.Map(
                raws.TryGetValue(reference.InstanceId, out var raw) ? raw : null);
        }

        return statuses;
    }

    private static Dictionary<WorkloadRef, WorkloadStatus> AllUnknown(
        IReadOnlyList<WorkloadRef> references, string message)
    {
        var statuses = new Dictionary<WorkloadRef, WorkloadStatus>(references.Count);
        foreach (var reference in references)
        {
            statuses[reference] = new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Unknown,
                ProviderReady = false,
                Message = message,
            };
        }

        return statuses;
    }

    public async Task<WorkloadPreflightResult> PreflightAsync(WorkloadDesiredSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            return new WorkloadPreflightResult
            {
                Checks = new[]
                {
                    PreflightCheck.Fail(
                        "namespace-configured",
                        PreflightSeverity.Error,
                        "The workloads namespace is not configured (Workloads settings → kubernetes.namespace).",
                        "Set the target namespace in the workload-orchestrator settings."),
                },
            };
        }

        KubernetesClusterInspection inspection;
        IKubernetes? client = null;
        try
        {
            client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            inspection = await _clusterInspector.InspectAsync(client, ns, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Preflight could not build the API client; reporting the API server unreachable.");
            inspection = KubernetesClusterInspection.Unreachable(ex.Message);
        }

        if (client is not null && inspection.ResourceConstraints.Quotas.Count > 0)
        {
            inspection = inspection with
            {
                ResourceConstraints = inspection.ResourceConstraints with
                {
                    OwnUsage = await ReadOwnUsageOrNoneAsync(client, ns, spec, cancellationToken).ConfigureAwait(false),
                },
            };
        }

        var result = _preflightChecker.Check(spec, settings, inspection);

        if (spec.Kind != WorkloadKind.ScanPerNode || client is null || result.HasBlockingError)
        {
            return result;
        }

        try
        {
            var partition = await _objectClient
                .ListReadyNodesAsync(client, spec.NodeSelector, cancellationToken)
                .ConfigureAwait(false);
            return _preflightChecker.Check(spec with { ScanReadyNodeNames = partition.Matching }, settings, inspection) with
            {
                ReadyNodeNames = partition.Matching,
                IneligibleNodeNames = partition.Excluded,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Scan-per-node preflight could not enumerate Ready nodes; reporting a blocking error.");
            var checks = result.Checks.Where(c => c.Id != "scan-nodes-readable").ToList();
            checks.Add(PreflightCheck.Fail(
                "scan-nodes-readable",
                PreflightSeverity.Error,
                "Cluster nodes could not be enumerated for the scan-per-node run — the Ready-node read failed (likely a 403 on cluster-scoped nodes). Grant the read-only ClusterRole so nodes can be listed.",
                fixSnippet: "Grant the backend ServiceAccount cluster-scoped read on nodes (bind the optional read-only ClusterRole)."));
            return result with { Checks = checks };
        }
    }

    private async Task<IReadOnlyDictionary<FillResource, long>> ReadOwnUsageOrNoneAsync(
        IKubernetes client, string ns, WorkloadDesiredSpec spec, CancellationToken cancellationToken)
    {
        try
        {
            return await _clusterInspector
                .ReadOwnResourceUsageAsync(client, ns, KubernetesWorkloadRenderer.InstanceSelector(spec).AsReadOnly(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Preflight could not read the pods the instance already runs; judging the quota without them.");
            return new Dictionary<FillResource, long>();
        }
    }

    public Task<WorkloadLogs> GetRecentLogsAsync(
        WorkloadRef reference,
        int tailLines,
        bool previousContainer,
        CancellationToken cancellationToken = default)
        => GetRecentLogsAsync(reference, tailLines, previousContainer, replica: null, cancellationToken);

    public async Task<WorkloadLogs> GetRecentLogsAsync(
        WorkloadRef reference,
        int tailLines,
        bool previousContainer,
        string? replica,
        CancellationToken cancellationToken = default)
    {
        var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
        var ns = _namespaceResolver.Resolve(settings);
        if (string.IsNullOrWhiteSpace(ns))
        {
            return WorkloadLogs.Empty();
        }

        try
        {
            var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            return await _logReader
                .ReadAsync(client, ns, reference, tailLines, previousContainer, replica, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.RecentLogsClientFailed(ex, reference.InstanceId);
            return WorkloadLogs.Empty();
        }
    }

    public async Task<WorkloadAttachmentExistence> GetAttachmentExistenceAsync(
        IReadOnlyList<string> attachments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachments);

        try
        {
            var settings = await ResolveKubernetesSettingsAsync(cancellationToken).ConfigureAwait(false);
            var ns = _namespaceResolver.Resolve(settings);
            if (string.IsNullOrWhiteSpace(ns))
            {
                return WorkloadAttachmentExistence.Unreadable("the workloads namespace is not configured");
            }

            var client = await _clientFactory.CreateClientAsync(cancellationToken).ConfigureAwait(false);
            var listing = await _objectClient
                .ListNetworkAttachmentDefinitionsAsync(client, ns, cancellationToken).ConfigureAwait(false);

            switch (listing.UnavailableReason)
            {
                case null:
                    var listed = new HashSet<string>(listing.Items.Select(i => i.Name), StringComparer.Ordinal);
                    return WorkloadAttachmentExistence.Read(
                        attachments.Where(name => !listed.Contains(name)).ToList());
                case KubernetesNetworkAttachmentUnavailableReasons.NoneInNamespace:
                case KubernetesNetworkAttachmentUnavailableReasons.MultusNotInstalled:
                    return WorkloadAttachmentExistence.Read([.. attachments]);
                default:
                    return WorkloadAttachmentExistence.Unreadable(
                        $"the network attachment definitions could not be listed ({listing.UnavailableReason})");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.AttachmentListFailed(ex, string.Join(", ", attachments));
            }

            return WorkloadAttachmentExistence.Unreadable("the Kubernetes API server could not be asked which attachments exist");
        }
    }

    private async Task<KubernetesProviderSettings> ResolveKubernetesSettingsAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var settingsService = scope.ServiceProvider.GetRequiredService<IWorkloadOrchestratorSettingsService>();
        var response = await settingsService.GetAsync(ct).ConfigureAwait(false);
        return KubernetesProviderSettings.From(response.Settings);
    }

    private async Task<RegistryCredential?> ResolveImagePullFallbackAsync(string image, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var resolver = scope.ServiceProvider.GetService<IWorkloadImageRegistryCredentialResolver>();
        if (resolver is null)
        {
            return null;
        }

        var host = ResolveImageRegistryHost(image);
        return host is null ? null : await resolver.ResolveAsync(host, ct).ConfigureAwait(false);
    }

    private static string? ResolveImageRegistryHost(string image)
    {
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        var firstSlash = image.IndexOf('/', StringComparison.Ordinal);
        if (firstSlash <= 0)
        {
            return null;
        }

        var firstSegment = image[..firstSlash];
        var looksLikeHost = firstSegment.Contains('.', StringComparison.Ordinal)
            || firstSegment.Contains(':', StringComparison.Ordinal)
            || firstSegment.Equals("localhost", StringComparison.OrdinalIgnoreCase);

        return looksLikeHost ? firstSegment : null;
    }

    private static string BuildDockerConfigJson(string registryHost, string username, string password)
    {
        var auth = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{username}:{password}"));
        var config = new System.Text.Json.Nodes.JsonObject
        {
            ["auths"] = new System.Text.Json.Nodes.JsonObject
            {
                [registryHost] = new System.Text.Json.Nodes.JsonObject
                {
                    ["username"] = username,
                    ["password"] = password,
                    ["auth"] = auth,
                },
            },
        };
        return config.ToJsonString();
    }

    private static WorkloadApplyResult? MapNonSuccess(KubernetesApplyOutcome outcome)
    {
        if (outcome.Succeeded)
        {
            return null;
        }

        if (outcome.IsConflict)
        {
            return WorkloadApplyResult.Conflict(
                outcome.ConflictingFieldManager ?? "unknown",
                outcome.Error);
        }

        if (outcome.Unreachable)
        {
            return WorkloadApplyResult.Failed(WorkloadApplyReason.ProviderUnreachable, outcome.Error);
        }

        if (outcome.Rejected)
        {
            return WorkloadApplyResult.Failed(WorkloadApplyReason.Rejected, outcome.Error);
        }

        return WorkloadApplyResult.Failed(WorkloadApplyReason.Error, outcome.Error);
    }
}

internal static partial class KubernetesWorkloadProviderLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "PVC {Pvc} of instance {InstanceId} is still being deleted (Terminating); the rest is applied and the apply retries next pass.")]
    internal static partial void PvcTerminating(this ILogger logger, string pvc, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Op} of instance {InstanceId}: provider unreachable; no-op (the reconciler retries).")]
    internal static partial void WorkloadProviderUnreachable(this ILogger logger, string op, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Op} of instance {InstanceId}: no workload object matches the instance selector; no-op.")]
    internal static partial void WorkloadObjectNotFound(this ILogger logger, string op, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GetStatus of instance {InstanceId} failed; reporting Unknown.")]
    internal static partial void GetStatusFailed(this ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Fleet GetStatus of {Count} instances failed; reporting Unknown.")]
    internal static partial void FleetGetStatusFailed(this ILogger logger, Exception exception, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "GetRecentLogs of instance {InstanceId} could not build the API client; returning empty logs.")]
    internal static partial void RecentLogsClientFailed(this ILogger logger, Exception exception, Guid instanceId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not list the network attachment definitions to check that [{Attachments}] exist.")]
    internal static partial void AttachmentListFailed(this ILogger logger, Exception exception, string attachments);
}
