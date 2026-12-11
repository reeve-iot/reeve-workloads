using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.DesiredSpec;

namespace Reeve.Workloads.Core;

internal enum DeployableParameterApplyContext
{
    Reconcile,
    IntentReplay,
    UpdateCandidate,
    UpdateRollback,
    RollbackTargetRender,
    RolloutApproval,
}

internal sealed class DeployableParameterBuilder(
    WorkloadParameterSecretCodec secrets,
    IWorkloadParameterReferenceResolver references)
{
    internal sealed record Result(
        IReadOnlyDictionary<string, string?> Stored,
        IReadOnlyDictionary<string, string?> Values,
        IReadOnlyDictionary<string, string?> ReferencesForHash,
        IReadOnlyDictionary<string, string?> UnpinnedReferences,
        IReadOnlySet<string> PasswordNames,
        DeployableParameterApplyContext Context)
    {
        internal string? StoredSpecPolicyFallbackParameter { get; init; }
    }

    internal async ValueTask<Result> BuildAsync(
        WorkloadManifest schema,
        IReadOnlyDictionary<string, string?> stored,
        WorkloadProviderDescriptor provider,
        DeployableParameterApplyContext context,
        IReadOnlyDictionary<string, string?>? submitted = null,
        IReadOnlySet<string>? ambiguousKeys = null,
        WorkloadManifest? storedSchema = null,
        IReadOnlyCollection<string>? passwordParameterNames = null,
        CancellationToken cancellationToken = default,
        WorkloadParameterReferenceContext? referenceScope = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(stored);
        var merged = submitted is null || submitted.Count == 0
            ? stored
            : Update.WorkloadUpdateCandidateParameters.Merge(schema, stored, submitted, ambiguousKeys);
        var deployStored = passwordParameterNames is null ? secrets.Unprotect(storedSchema ?? schema, stored)
            : secrets.UnprotectNamed(storedSchema ?? schema, stored, passwordParameterNames);
        var deployValues = submitted is null || submitted.Count == 0
            ? deployStored
            : Update.WorkloadUpdateCandidateParameters.Merge(schema, deployStored, submitted, ambiguousKeys);
        deployValues = WithSubmittedUndeclaredPasswords(schema, deployValues, submitted, ambiguousKeys, passwordParameterNames);
        var passwordNames = WorkloadPasswordNames.For(schema, passwordParameterNames);
        var validatesNonPasswordPolicies = ValidatesNonPasswordPolicies(context);
        var fallbackParameter = validatesNonPasswordPolicies
            ? null
            : FindStoredSpecPolicyFallback(schema, deployValues, provider, passwordNames);
        var resolved = validatesNonPasswordPolicies
            ? await WorkloadParameterReferenceResolutionHelper.ResolveAsync(
                schema, deployValues, provider, references, passwordNames, referenceScope, cancellationToken).ConfigureAwait(false)
            : await WorkloadParameterReferenceResolutionHelper.ResolveForStoredSpecAsync(
                schema, deployValues, provider, references, passwordNames, referenceScope, cancellationToken).ConfigureAwait(false);
        return new Result(merged, resolved.Values, resolved.ReferencesForHash, resolved.UnpinnedReferences, passwordNames, context)
        {
            StoredSpecPolicyFallbackParameter = fallbackParameter,
        };
    }

    private static bool ValidatesNonPasswordPolicies(DeployableParameterApplyContext context)
        => context is DeployableParameterApplyContext.Reconcile
            or DeployableParameterApplyContext.UpdateCandidate
            or DeployableParameterApplyContext.RollbackTargetRender;

    private static IReadOnlyDictionary<string, string?> WithSubmittedUndeclaredPasswords(
        WorkloadManifest schema,
        IReadOnlyDictionary<string, string?> deployValues,
        IReadOnlyDictionary<string, string?>? submitted,
        IReadOnlySet<string>? ambiguousKeys,
        IReadOnlyCollection<string>? passwordParameterNames)
    {
        if (submitted is null || passwordParameterNames is not { Count: > 0 })
        {
            return deployValues;
        }

        var declared = schema.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, string?>? extended = null;
        foreach (var name in passwordParameterNames)
        {
            if (declared.Contains(name) || ambiguousKeys?.Contains(name) == true || !submitted.TryGetValue(name, out var value)
                || value == "***") continue;
            extended ??= new Dictionary<string, string?>(deployValues, StringComparer.Ordinal);
            extended[name] = value;
        }

        return extended ?? deployValues;
    }

    private static string? FindStoredSpecPolicyFallback(
        WorkloadManifest schema,
        IReadOnlyDictionary<string, string?> deployValues,
        WorkloadProviderDescriptor provider,
        IReadOnlySet<string> passwordNames)
    {
        try
        {
            _ = WorkloadParameterResolver.Resolve(schema, deployValues, provider, passwordNames);
            return null;
        }
        catch (WorkloadParameterResolutionException ex) when (!WorkloadParameterResolver.IsPasswordKey(passwordNames, ex.ParameterName))
        {
            return ex.ParameterName;
        }
    }

    internal static WorkloadParameterReferenceContext Scope(Reeve.Workloads.Abstractions.Domain.Entities.WorkloadInstance instance)
        => new()
        {
            WorkloadId = instance.WorkloadId,
            ParameterName = string.Empty,
            GroupId = instance.GroupId,
            GroupInstanceId = instance.GroupInstanceId,
            InstanceId = instance.Id,
        };

    internal static WorkloadParameterReferenceContext Scope(string workloadId, string groupId, Guid groupInstanceId, Guid? instanceId)
        => new()
        {
            WorkloadId = workloadId,
            ParameterName = string.Empty,
            GroupId = groupId,
            GroupInstanceId = groupInstanceId,
            InstanceId = instanceId,
        };
}
