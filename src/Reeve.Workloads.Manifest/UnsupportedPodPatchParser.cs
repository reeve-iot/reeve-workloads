using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class UnsupportedPodPatchParser
{
    private static readonly HashSet<string> JsonPatchOps = new(StringComparer.Ordinal)
    {
        "add", "remove", "replace", "move", "copy", "test",
    };

    private static readonly HashSet<string> JsonPatchOpKeys = new(StringComparer.Ordinal) { "op", "path", "from", "value" };

    internal static UnsupportedPodPatch? Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.unsupportedPodPatch";
        if (!wl.TryGetProperty("unsupportedPodPatch", out var patchEl))
            return null;
        if (patchEl.ValueKind == JsonValueKind.Null)
            return null;

        if (patchEl.ValueKind != JsonValueKind.Array)
            errs.Add(new(path, $"Field 'unsupportedPodPatch' must be a JSON array (RFC 6902) but was {patchEl.ValueKind}.", DeploymentValidationCodes.WrongType));
        else
            ValidateOperations(patchEl, path, errs);

        return new UnsupportedPodPatch
        {
            RawJson = patchEl.GetRawText(),
            Body = patchEl.Clone(),
        };
    }

    private static void ValidateOperations(JsonElement patchEl, string path, List<DeploymentValidationError> errs)
    {
        var i = 0;
        foreach (var op in patchEl.EnumerateArray())
        {
            var opPath = $"{path}[{i}]";
            if (op.ValueKind != JsonValueKind.Object)
                errs.Add(new(opPath, $"Each RFC 6902 operation must be a JSON object but was {op.ValueKind}.", DeploymentValidationCodes.InvalidJsonPatch));
            else
                ValidateOperation(op, opPath, errs);
            i++;
        }
    }

    private static void ValidateOperation(JsonElement op, string opPath, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(op, opPath, JsonPatchOpKeys, errs);
        var opName = op.TryGetProperty("op", out var opEl) && opEl.ValueKind == JsonValueKind.String ? opEl.GetString() : null;
        if (opName is null || !JsonPatchOps.Contains(opName))
            errs.Add(new($"{opPath}.op", $"RFC 6902 op '{opName}' is not one of add/remove/replace/move/copy/test.", DeploymentValidationCodes.InvalidJsonPatch));

        if (!op.TryGetProperty("path", out var ptrEl) || !IsJsonPointer(ptrEl))
            errs.Add(new($"{opPath}.path", "RFC 6902 op requires a valid JSON Pointer 'path' (e.g. /spec/hostPID).", DeploymentValidationCodes.InvalidJsonPatch));

        if (opName is "add" or "replace" or "test" && !op.TryGetProperty("value", out _))
            errs.Add(new(opPath, $"RFC 6902 op '{opName}' requires a 'value'.", DeploymentValidationCodes.InvalidJsonPatch));

        ValidateFrom(op, opName, opPath, errs);
    }

    private static void ValidateFrom(JsonElement op, string? opName, string opPath, List<DeploymentValidationError> errs)
    {
        var fromPresent = op.TryGetProperty("from", out var fromEl) && fromEl.ValueKind != JsonValueKind.Null;
        if (fromPresent && !IsJsonPointer(fromEl))
            errs.Add(new($"{opPath}.from", "RFC 6902 'from' must be a valid JSON Pointer (e.g. /spec/x).", DeploymentValidationCodes.InvalidJsonPatch));
        if (opName is "move" or "copy" && !fromPresent)
            errs.Add(new(opPath, $"RFC 6902 op '{opName}' requires a 'from' JSON Pointer.", DeploymentValidationCodes.InvalidJsonPatch));
    }

    private static bool IsJsonPointer(JsonElement el)
        => el.ValueKind == JsonValueKind.String && JsonPointerPattern.IsMatch(el.GetString() ?? "");
}
