using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadVolumesParser
{
    private static readonly HashSet<string> VolumeKeys = new(StringComparer.Ordinal) { "id", MountPathKey, "size", CriticalityKey, DescriptionKey, "accessMode" };

    internal static List<WorkloadVolume> Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.volumes";
        var volumes = new List<WorkloadVolume>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (v, vPath) in ObjectItems(wl, "volumes", path, "volume", errs))
            volumes.Add(ParseVolume(v, vPath, path, seenIds, errs));
        return volumes;
    }

    private static WorkloadVolume ParseVolume(
        JsonElement v, string vPath, string path, HashSet<string> seenIds, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(v, vPath, VolumeKeys, errs);

        var vid = ReadRequiredString(v, "id", $"{vPath}.id", errs) ?? string.Empty;
        var mountPath = ReadRequiredString(v, MountPathKey, $"{vPath}.mountPath", errs) ?? string.Empty;
        var size = ReadRequiredString(v, "size", $"{vPath}.size", errs) ?? string.Empty;
        var accessMode = ReadOptionalStringChecked(v, "accessMode", $"{vPath}.accessMode", errs) ?? "rwo";

        if (!string.IsNullOrEmpty(vid) && !SlugPattern.IsMatch(vid))
            errs.Add(new($"{vPath}.id", $"volume id '{vid}' must match ^[a-z0-9-]{{1,40}}$.", DeploymentValidationCodes.InvalidVolumeId));
        if (!string.IsNullOrEmpty(vid) && !seenIds.Add(vid))
            errs.Add(new(path, $"Duplicate volume id '{vid}'.", DeploymentValidationCodes.DuplicateVolumeId));
        if (!string.IsNullOrEmpty(mountPath) && mountPath[0] != '/')
            errs.Add(new($"{vPath}.mountPath", $"volume mountPath '{mountPath}' must be an absolute path.", DeploymentValidationCodes.InvalidMountPath));
        if (!string.IsNullOrEmpty(size) && !WorkloadPathPolicy.IsValidQuantity(size))
            errs.Add(new($"{vPath}.size", $"volume size '{size}' is not a valid Kubernetes quantity (e.g. 64Mi, 1Gi).", DeploymentValidationCodes.InvalidQuantity));
        if (!string.Equals(accessMode, "rwo", StringComparison.Ordinal))
            errs.Add(new($"{vPath}.accessMode", $"volume accessMode '{accessMode}' must be 'rwo' in schemaVersion 1.", DeploymentValidationCodes.InvalidAccessMode));

        return new WorkloadVolume
        {
            Id = vid,
            MountPath = mountPath,
            Size = size,
            Criticality = ReadRequiredEnum(v, CriticalityKey, $"{vPath}.criticality", errs, ParseCriticality, VolumeCriticality.Cache),
            Description = ReadOptionalStringChecked(v, DescriptionKey, $"{vPath}.description", errs),
            AccessMode = accessMode,
        };
    }
}
