using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadObservabilityParser
{
    private static readonly HashSet<string> ObservabilityKeys = new(StringComparer.Ordinal) { "metrics" };
    private static readonly HashSet<string> MetricsKeys = new(StringComparer.Ordinal) { "port", "path" };

    internal static WorkloadObservability? Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.observability";
        if (!TryGetObject(wl, "observability", path, required: false, errs, out var obs))
            return null;

        RejectUnknownKeys(obs, path, ObservabilityKeys, errs);

        WorkloadMetrics? metrics = null;
        var mPath = $"{path}.metrics";
        if (TryGetObject(obs, "metrics", mPath, required: false, errs, out var m))
        {
            RejectUnknownKeys(m, mPath, MetricsKeys, errs);
            var parsedPort = ReadRequiredInt(m, "port", $"{mPath}.port", errs);
            var port = parsedPort ?? 0;
            var metricsPath = ReadRequiredString(m, "path", $"{mPath}.path", errs) ?? string.Empty;

            if (parsedPort is { } declaredPort && !IsValidPort(declaredPort))
                errs.Add(new($"{mPath}.port", $"metrics.port {declaredPort} is out of range (1–65535).", DeploymentValidationCodes.InvalidPort));
            if (!string.IsNullOrEmpty(metricsPath) && metricsPath[0] != '/')
                errs.Add(new($"{mPath}.path", $"metrics.path '{metricsPath}' must start with '/'.", DeploymentValidationCodes.InvalidMetricsPath));

            metrics = new WorkloadMetrics { Port = port, Path = metricsPath };
        }
        return new WorkloadObservability { Metrics = metrics };
    }
}
