using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadEnvParser
{
    private static readonly HashSet<string> EnvKeys = new(StringComparer.Ordinal) { "name", "from" };

    internal static List<WorkloadEnv> Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.env";
        var list = new List<WorkloadEnv>();
        foreach (var (e, ePath) in ObjectItems(wl, "env", path, "env entry", errs))
        {
            RejectUnknownKeys(e, ePath, EnvKeys, errs);
            var envName = ReadRequiredString(e, "name", $"{ePath}.name", errs) ?? string.Empty;
            if (!string.IsNullOrEmpty(envName) && !EnvNamePattern.IsMatch(envName))
            {
                errs.Add(new(
                    $"{ePath}.name",
                    $"env.name must match ^[A-Za-z_][A-Za-z0-9_]*$ but was '{envName}'.",
                    DeploymentValidationCodes.InvalidEnvName));
            }

            list.Add(new WorkloadEnv
            {
                Name = envName,
                From = ReadRequiredString(e, "from", $"{ePath}.from", errs) ?? string.Empty,
            });
        }
        return list;
    }
}
