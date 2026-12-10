using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadExtensionsParser
{
    internal static WorkloadExtensions Parse(
        JsonElement wl, string parent, List<DeploymentValidationError> errs,
        IReadOnlyList<IWorkloadExtensionValidator> extensionValidators)
    {
        var path = $"{parent}.extensions";
        var byNamespace = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);

        var shapeRejected = ReadNamespaces(wl, path, byNamespace, declared, errs);

        foreach (var validator in extensionValidators)
        {
            if (byNamespace.TryGetValue(validator.Namespace, out var owned))
            {
                validator.Validate(wl, owned, $"{path}.{validator.Namespace}", errs);
            }
            else if (validator.Required && !shapeRejected && !declared.Contains(validator.Namespace))
            {
                errs.Add(new(
                    $"{path}.{validator.Namespace}",
                    $"Required extension namespace '{validator.Namespace}' is missing. Every workload must declare it; "
                    + "a misspelled namespace reads as a foreign host's and would drop the contract silently.",
                    DeploymentValidationCodes.MissingExtensionNamespace));
            }
        }

        return byNamespace.Count == 0
            ? WorkloadExtensions.None
            : new WorkloadExtensions { ByNamespace = byNamespace };
    }

    private static bool ReadNamespaces(
        JsonElement wl, string path, Dictionary<string, JsonElement> byNamespace, HashSet<string> declared,
        List<DeploymentValidationError> errs)
    {
        if (!wl.TryGetProperty("extensions", out var el) || el.ValueKind == JsonValueKind.Null)
            return false;

        if (el.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(path, $"'extensions' must be a JSON object of host namespaces but was {el.ValueKind}.", DeploymentValidationCodes.InvalidExtensionShape));
            return true;
        }

        foreach (var ns in el.EnumerateObject())
        {
            if (!declared.Add(ns.Name))
            {
                errs.Add(new($"{path}.{ns.Name}", $"Extension namespace '{ns.Name}' is declared more than once; only the first would be carried.", DeploymentValidationCodes.InvalidExtensionShape));
                continue;
            }

            if (ns.Value.ValueKind != JsonValueKind.Object)
            {
                errs.Add(new($"{path}.{ns.Name}", $"Extension namespace '{ns.Name}' must be a JSON object but was {ns.Value.ValueKind}.", DeploymentValidationCodes.InvalidExtensionShape));
                continue;
            }

            byNamespace[ns.Name] = ns.Value.Clone();
        }

        return false;
    }
}
