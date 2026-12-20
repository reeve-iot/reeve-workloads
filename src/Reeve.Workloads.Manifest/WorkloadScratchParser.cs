using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain.DesiredSpec;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadScratchParser
{
    private const string ScratchKey = "scratch";

    private const string MediumKey = "medium";

    private static readonly HashSet<string> ScratchKeys = new(StringComparer.Ordinal) { MountPathKey, "size", MediumKey };

    internal static List<WorkloadScratchMount> Parse(
        JsonElement wl, string parent, IEnumerable<string> otherMountPaths, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.{ScratchKey}";
        var mounts = new List<WorkloadScratchMount>();
        var taken = otherMountPaths.Where(p => !string.IsNullOrEmpty(p)).ToHashSet(StringComparer.Ordinal);
        foreach (var (item, itemPath) in ObjectItems(wl, ScratchKey, path, "scratch directory", errs))
        {
            RejectUnknownKeys(item, itemPath, ScratchKeys, errs);

            var mountPath = ReadRequiredString(item, MountPathKey, $"{itemPath}.mountPath", errs) ?? string.Empty;
            var size = ReadRequiredString(item, "size", $"{itemPath}.size", errs) ?? string.Empty;

            if (!string.IsNullOrEmpty(mountPath) && (mountPath[0] != '/' || mountPath.Split('/').Contains("..")))
                errs.Add(new($"{itemPath}.mountPath", $"scratch mountPath '{mountPath}' must be an absolute path without '..'.", DeploymentValidationCodes.InvalidMountPath));
            else if (!string.IsNullOrEmpty(mountPath) && !taken.Add(mountPath))
                errs.Add(new($"{itemPath}.mountPath", $"scratch mountPath '{mountPath}' is already mounted by another scratch directory, a volume, a configMapMount or a host path of this workload.", DeploymentValidationCodes.DuplicateMountPath));
            if (!string.IsNullOrEmpty(size)
                && (!WorkloadPathPolicy.IsValidQuantity(size) || !StorageQuantity.TryParseBytes(size, out var bytes) || bytes < 1))
                errs.Add(new($"{itemPath}.size", $"scratch size '{size}' is not a positive Kubernetes quantity (e.g. 64Mi); a scratch directory is always bounded.", DeploymentValidationCodes.InvalidQuantity));

            var medium = ReadOptionalEnum(item, MediumKey, $"{itemPath}.medium", errs, ParseScratchMedium, ScratchMedium.Memory);

            mounts.Add(new WorkloadScratchMount { MountPath = mountPath, Size = size, Medium = medium });
        }

        return mounts;
    }
}
