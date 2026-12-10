using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class ConfigMapMountsParser
{
    private static readonly HashSet<string> ConfigMapMountKeys = new(StringComparer.Ordinal) { MountPathKey, ParameterKey };

    internal static List<ConfigMapMount> Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.configMapMount";
        var mounts = new List<ConfigMapMount>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (cm, cmPath) in ObjectItems(wl, "configMapMount", path, "configMapMount", errs))
        {
            RejectUnknownKeys(cm, cmPath, ConfigMapMountKeys, errs);

            var mountPath = ReadRequiredString(cm, MountPathKey, $"{cmPath}.mountPath", errs) ?? string.Empty;
            var parameter = ReadRequiredString(cm, ParameterKey, $"{cmPath}.parameter", errs) ?? string.Empty;

            if (!string.IsNullOrEmpty(mountPath) && mountPath[0] != '/')
                errs.Add(new($"{cmPath}.mountPath", $"configMapMount mountPath '{mountPath}' must be an absolute path.", DeploymentValidationCodes.InvalidConfigMapMountPath));
            if (!string.IsNullOrEmpty(mountPath) && !seenPaths.Add(mountPath))
                errs.Add(new(path, $"Duplicate configMapMount mountPath '{mountPath}'.", DeploymentValidationCodes.DuplicateConfigMapMountPath));

            mounts.Add(new ConfigMapMount { MountPath = mountPath, Parameter = parameter });
        }
        return mounts;
    }
}
