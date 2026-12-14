using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadParser
{
    private static readonly HashSet<string> WorkloadKeys = new(StringComparer.Ordinal)
    {
        "id", DisplayNameKey, DescriptionKey, "image", "kind", "resources", "network", "privileges", "volumes",
        "scratch", "configMapMount", "health", "extensions", "hostRequirements", "observability", "env", "parameters",
        "unsupportedPodPatch",
        ProtocolKey, "apiSchema",
    };

    private static readonly (string Field, string Parent, string Fate)[] EvictedFields =
    {
        (ProtocolKey, "", "it belongs in a host extension (extensions.<namespace>)"),
        ("apiSchema", "", "it belongs in a host extension (extensions.<namespace>)"),
        ("adapterType", "health", "nothing reads it"),
    };

    internal static WorkloadManifest Parse(
        JsonElement wl, string path, List<DeploymentValidationError> errs,
        IReadOnlyList<IWorkloadExtensionValidator> extensionValidators)
    {
        if (wl.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(path, $"Each workload must be a JSON object but was {wl.ValueKind}.", DeploymentValidationCodes.NotAnObject));
            return new WorkloadManifest
            {
                Id = string.Empty,
                DisplayName = string.Empty,
                Image = new WorkloadImage { Ref = string.Empty, Digest = string.Empty },
                Kind = WorkloadKind.Service,
                Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
            };
        }

        RejectUnknownKeys(wl, path, WorkloadKeys, errs);

        var id = ReadRequiredString(wl, "id", $"{path}.id", errs);
        var displayName = ReadRequiredString(wl, DisplayNameKey, $"{path}.displayName", errs);
        var description = ReadOptionalStringChecked(wl, DescriptionKey, $"{path}.description", errs);
        var image = WorkloadImageParser.Parse(wl, path, errs);
        var kind = ReadRequiredEnum(wl, "kind", $"{path}.kind", errs, ParseKind, WorkloadKind.Service);
        var resources = WorkloadResourcesParser.Parse(wl, path, errs);
        var network = WorkloadNetworkParser.Parse(wl, path, errs);
        var privileges = WorkloadPrivilegesParser.Parse(wl, path, errs);
        var volumes = WorkloadVolumesParser.Parse(wl, path, errs);
        var configMapMounts = ConfigMapMountsParser.Parse(wl, path, errs);
        var scratch = WorkloadScratchParser.Parse(
            wl,
            path,
            volumes.Select(v => v.MountPath)
                .Concat(configMapMounts.Select(m => m.MountPath))
                .Concat((privileges?.HostPaths ?? []).Select(h => h.MountPath)),
            errs);
        var health = WorkloadHealthParser.Parse(wl, path, errs);
        RejectEvictedFields(wl, path, errs);
        var extensions = WorkloadExtensionsParser.Parse(wl, path, errs, extensionValidators);
        var hostRequirements = HostRequirementsParser.Parse(wl, path, errs);
        var observability = WorkloadObservabilityParser.Parse(wl, path, errs);
        var env = WorkloadEnvParser.Parse(wl, path, errs);
        var parameters = WorkloadParametersParser.Parse(wl, path, errs);
        var patch = UnsupportedPodPatchParser.Parse(wl, path, errs);

        return new WorkloadManifest
        {
            Id = id ?? string.Empty,
            DisplayName = displayName ?? string.Empty,
            Description = description,
            Image = image,
            Kind = kind,
            Resources = resources,
            Network = network,
            Privileges = privileges,
            Volumes = volumes,
            ConfigMapMounts = configMapMounts,
            Scratch = scratch,
            Health = health,
            Extensions = extensions,
            HostRequirements = hostRequirements,
            Observability = observability,
            Env = env,
            Parameters = parameters,
            UnsupportedPodPatch = patch,
        };
    }

    private static void RejectEvictedFields(JsonElement wl, string path, List<DeploymentValidationError> errs)
    {
        foreach (var (field, parent, fate) in EvictedFields)
        {
            var container = wl;
            if (parent.Length > 0
                && (!wl.TryGetProperty(parent, out container) || container.ValueKind != JsonValueKind.Object))
            {
                continue;
            }

            if (!container.TryGetProperty(field, out _))
            {
                continue;
            }

            var fieldPath = parent.Length > 0 ? $"{path}.{parent}.{field}" : $"{path}.{field}";
            errs.Add(new(
                fieldPath,
                $"'{field}' is not a manifest field: {fate}. Re-publish the plugin against the current schema.",
                DeploymentValidationCodes.EvictedManifestField));
        }
    }

    private static WorkloadKind? ParseKind(string? s) => s switch
    {
        "service" => WorkloadKind.Service,
        "single-node" => WorkloadKind.SingleNode,
        "per-node" => WorkloadKind.PerNode,
        "scan-per-node" => WorkloadKind.ScanPerNode,
        _ => null,
    };
}
