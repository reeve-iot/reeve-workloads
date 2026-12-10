using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadResourcesParser
{
    private static readonly HashSet<string> ResourcesKeys = new(StringComparer.Ordinal) { "requests", "limits" };
    private static readonly HashSet<string> QuantityKeys = new(StringComparer.Ordinal) { "cpu", "memory" };

    internal static WorkloadResources? Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.resources";
        if (!TryGetObject(wl, "resources", path, required: false, errs, out var res))
            return null;

        RejectUnknownKeys(res, path, ResourcesKeys, errs);

        return new WorkloadResources
        {
            Requests = ParseQuantities(res, "requests", $"{path}.requests", errs),
            Limits = ParseQuantities(res, "limits", $"{path}.limits", errs),
        };
    }

    private static ResourceQuantities? ParseQuantities(JsonElement parentEl, string field, string path, List<DeploymentValidationError> errs)
    {
        if (!TryGetObject(parentEl, field, path, required: false, errs, out var q))
            return null;

        RejectUnknownKeys(q, path, QuantityKeys, errs);

        var cpu = ReadOptionalStringChecked(q, "cpu", $"{path}.cpu", errs);
        var memory = ReadOptionalStringChecked(q, "memory", $"{path}.memory", errs);

        if (cpu is not null && !WorkloadPathPolicy.IsValidQuantity(cpu))
            errs.Add(new($"{path}.cpu", $"'{cpu}' is not a valid Kubernetes CPU quantity (e.g. 100m, 0.5).", DeploymentValidationCodes.InvalidQuantity));
        if (memory is not null && !WorkloadPathPolicy.IsValidQuantity(memory))
            errs.Add(new($"{path}.memory", $"'{memory}' is not a valid Kubernetes memory quantity (e.g. 256Mi, 1Gi).", DeploymentValidationCodes.InvalidQuantity));

        return new ResourceQuantities { Cpu = cpu, Memory = memory };
    }
}
