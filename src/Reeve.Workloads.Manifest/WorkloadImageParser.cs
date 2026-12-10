using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadImageParser
{
    private static readonly HashSet<string> ImageKeys = new(StringComparer.Ordinal) { "ref", "digest", "tag", "platforms", "component" };

    private static readonly string[] ImageComponentExclusiveKeys = { "ref", "digest", "tag" };

    internal static WorkloadImage Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.image";
        if (!TryGetObject(wl, "image", path, required: true, errs, out var img))
            return new WorkloadImage { Ref = string.Empty, Digest = string.Empty };

        RejectUnknownKeys(img, path, ImageKeys, errs);

        var platforms = ReadPlatforms(img, path, errs);

        var hasComponentKey = img.TryGetProperty("component", out var componentEl)
            && componentEl.ValueKind != JsonValueKind.Null;
        return hasComponentKey
            ? ParseComponentImage(img, path, platforms, errs)
            : ParseReferenceImage(img, path, platforms, errs);
    }

    private static List<string> ReadPlatforms(JsonElement img, string path, List<DeploymentValidationError> errs)
    {
        var platforms = ReadStringArray(img, "platforms", $"{path}.platforms", errs);
        for (var pi = 0; pi < platforms.Count; pi++)
        {
            if (!WorkloadPathPolicy.IsValidPlatformToken(platforms[pi]))
            {
                errs.Add(new(
                    $"{path}.platforms[{pi}]",
                    $"image.platforms[] entry '{platforms[pi]}' is not a valid os/arch token (e.g. linux/amd64).",
                    DeploymentValidationCodes.InvalidPlatformToken));
            }
        }

        return platforms;
    }

    private static WorkloadImage ParseComponentImage(
        JsonElement img, string path, List<string> platforms, List<DeploymentValidationError> errs)
    {
        var component = ReadRequiredString(img, "component", $"{path}.component", errs) ?? string.Empty;

        if (!string.IsNullOrEmpty(component) && !SlugPattern.IsMatch(component))
        {
            errs.Add(new(
                $"{path}.component",
                $"image.component '{component}' must match ^[a-z0-9-]{{1,40}}$.",
                DeploymentValidationCodes.InvalidImageComponent));
        }

        foreach (var forbidden in ImageComponentExclusiveKeys)
        {
            if (IsMeaningfullyPresent(img, forbidden))
            {
                errs.Add(new(
                    $"{path}.{forbidden}",
                    $"image.{forbidden} must not be combined with image.component — the product-image form is " +
                    "mutually exclusive with ref/digest/tag.",
                    DeploymentValidationCodes.ImageComponentConflict));
            }
        }

        return new WorkloadImage
        {
            Component = component,
            Ref = string.Empty,
            Digest = string.Empty,
            Platforms = platforms,
        };
    }

    private static WorkloadImage ParseReferenceImage(
        JsonElement img, string path, List<string> platforms, List<DeploymentValidationError> errs)
    {
        var reference = ReadRequiredString(img, "ref", $"{path}.ref", errs) ?? string.Empty;
        var digest = ReadRequiredString(img, "digest", $"{path}.digest", errs) ?? string.Empty;

        if (!string.IsNullOrEmpty(reference) && reference.Contains('@'))
        {
            errs.Add(new(
                $"{path}.ref",
                "image.ref must be repository-only (no '@digest'); pin the image via the separate 'image.digest' field.",
                DeploymentValidationCodes.ImageRefHasTag));
        }
        else if (!string.IsNullOrEmpty(reference) && RefHasTag(reference))
        {
            errs.Add(new(
                $"{path}.ref",
                "image.ref must be repository-only (no ':tag'); the digest pins the image. Move any tag into 'image.tag'.",
                DeploymentValidationCodes.ImageRefHasTag));
        }

        if (!string.IsNullOrEmpty(reference) && !ImageRefPattern.IsMatch(reference))
        {
            errs.Add(new(
                $"{path}.ref",
                $"image.ref must match ^[A-Za-z0-9][A-Za-z0-9._:/-]{{0,254}}$ but was '{reference}'.",
                DeploymentValidationCodes.InvalidImageRef));
        }

        if (!string.IsNullOrEmpty(digest) && !DigestPattern.IsMatch(digest))
        {
            errs.Add(new(
                $"{path}.digest",
                $"image.digest must match ^sha256:[0-9a-f]{{64}}$ but was '{digest}'.",
                DeploymentValidationCodes.InvalidImageDigest));
        }

        return new WorkloadImage
        {
            Ref = reference,
            Digest = digest,
            Tag = ReadOptionalStringChecked(img, "tag", $"{path}.tag", errs),
            Platforms = platforms,
        };
    }

    private static bool IsMeaningfullyPresent(JsonElement obj, string field)
    {
        if (!obj.TryGetProperty(field, out var el) || el.ValueKind == JsonValueKind.Null)
            return false;
        if (el.ValueKind == JsonValueKind.String)
            return !string.IsNullOrEmpty(el.GetString());
        return true;
    }

    private static bool RefHasTag(string reference)
    {
        var lastSlash = reference.LastIndexOf('/');
        var lastSegment = lastSlash >= 0 ? reference[(lastSlash + 1)..] : reference;
        return lastSegment.Contains(':');
    }
}
