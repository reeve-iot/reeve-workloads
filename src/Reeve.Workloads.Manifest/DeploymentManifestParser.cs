using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

/// <summary>Strict parser and validator for the manifest <c>deployment</c> object: maps a <see cref="JsonElement"/> to a
/// typed <see cref="DeploymentManifest"/>, collecting every violation instead of throwing at the first — a non-empty <c>errors</c> list means reject, even when a model is still returned.</summary>
public static class DeploymentManifestParser
{
    private const int SupportedSchemaVersion = 1;

    private static readonly HashSet<string> LibraryBootstrapKeys = new(StringComparer.Ordinal) { "instanceId", "specHash" };

    private static readonly HashSet<string> DeploymentKeys = new(StringComparer.Ordinal) { "schemaVersion", "workloads" };

    /// <summary>Parses <paramref name="deployment"/> into a typed <see cref="DeploymentManifest"/>. Returns null only
    /// when the element isn't a JSON object; otherwise returns a best-effort model with problems reported via <paramref name="errors"/>.</summary>
    /// <exception cref="ArgumentException">An entry of <paramref name="extensionValidators"/> is null, returns null
    /// <see cref="IWorkloadExtensionValidator.BootstrapKeys"/>, or declares one of the library's own bootstrap keys.</exception>
    public static DeploymentManifest? Parse(
        JsonElement deployment,
        IReadOnlyList<IWorkloadExtensionValidator> extensionValidators,
        out IReadOnlyList<DeploymentValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(extensionValidators);
        var bootstrapKeys = CollectBootstrapKeys(extensionValidators);
        var errs = new List<DeploymentValidationError>();
        errors = errs;

        if (deployment.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(
                "deployment",
                $"The 'deployment' value must be a JSON object but was {deployment.ValueKind}.",
                DeploymentValidationCodes.NotAnObject));
            return null;
        }

        RejectUnknownKeys(deployment, "deployment", DeploymentKeys, errs);

        var schemaVersion = ReadRequiredInt(deployment, "schemaVersion", "deployment.schemaVersion", errs);
        if (schemaVersion is not null && schemaVersion.Value != SupportedSchemaVersion)
        {
            errs.Add(new(
                "deployment.schemaVersion",
                $"Unsupported schemaVersion {schemaVersion.Value}; this build understands schemaVersion {SupportedSchemaVersion} only.",
                DeploymentValidationCodes.UnsupportedSchemaVersion));
        }

        var workloads = new List<WorkloadManifest>();
        var workloadElements = new List<JsonElement>();
        if (!deployment.TryGetProperty("workloads", out var workloadsEl))
        {
            errs.Add(new("deployment.workloads", "Required field 'workloads' is missing.", DeploymentValidationCodes.MissingField));
        }
        else if (workloadsEl.ValueKind != JsonValueKind.Array)
        {
            errs.Add(new(
                "deployment.workloads",
                $"Field 'workloads' must be an array but was {workloadsEl.ValueKind}.",
                DeploymentValidationCodes.WrongType));
        }
        else
        {
            var i = 0;
            foreach (var wl in workloadsEl.EnumerateArray())
            {
                workloads.Add(WorkloadParser.Parse(wl, $"deployment.workloads[{i}]", errs, extensionValidators));
                workloadElements.Add(wl);
                i++;
            }

            if (i == 0)
                errs.Add(new("deployment.workloads", "A 'deployment' object must declare at least one workload.", DeploymentValidationCodes.NoWorkloads));
        }

        ValidateWorkloadIdUniqueness(workloads, errs);
        var siblingIds = workloads.Select(w => w.Id).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < workloads.Count; i++)
            WorkloadSemanticsValidator.Validate(workloads[i], workloadElements[i], $"deployment.workloads[{i}]", siblingIds, bootstrapKeys, errs);

        return new DeploymentManifest
        {
            SchemaVersion = schemaVersion ?? 0,
            Workloads = workloads,
        };
    }

    private static HashSet<string> CollectBootstrapKeys(IReadOnlyList<IWorkloadExtensionValidator> extensionValidators)
    {
        var keys = new HashSet<string>(LibraryBootstrapKeys, StringComparer.Ordinal);
        for (var i = 0; i < extensionValidators.Count; i++)
        {
            var validator = extensionValidators[i]
                ?? throw new ArgumentException($"Extension validator [{i}] is null.", nameof(extensionValidators));
            var declared = validator.BootstrapKeys
                ?? throw new ArgumentException(
                    $"Extension validator '{validator.Namespace}' returned null BootstrapKeys; a host resolving none returns an empty set.",
                    nameof(extensionValidators));
            foreach (var key in declared)
            {
                if (LibraryBootstrapKeys.Contains(key))
                {
                    throw new ArgumentException(
                        $"Extension validator '{validator.Namespace}' declares bootstrap key '{key}', which the library "
                        + "resolves itself (instanceId, specHash). A host declares only the keys it resolves.",
                        nameof(extensionValidators));
                }

                keys.Add(key);
            }
        }

        return keys;
    }

    private static void ValidateWorkloadIdUniqueness(List<WorkloadManifest> workloads, List<DeploymentValidationError> errs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < workloads.Count; i++)
        {
            var id = workloads[i].Id;
            if (string.IsNullOrEmpty(id))
                continue;
            if (!SlugPattern.IsMatch(id))
                errs.Add(new($"deployment.workloads[{i}].id", $"workload id '{id}' must match ^[a-z0-9-]{{1,40}}$.", DeploymentValidationCodes.InvalidWorkloadId));
            if (!seen.Add(id))
                errs.Add(new($"deployment.workloads[{i}].id", $"Duplicate workload id '{id}' within the deployment.", DeploymentValidationCodes.DuplicateWorkloadId));
        }
    }
}
