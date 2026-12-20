using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Manifest;

internal static class ManifestReader
{
    internal static IEnumerable<(JsonElement Item, string Path)> ObjectItems(
        JsonElement parent, string field, string path, string itemNoun, List<DeploymentValidationError> errs)
    {
        if (!parent.TryGetProperty(field, out var array))
            yield break;
        if (array.ValueKind != JsonValueKind.Array)
        {
            errs.Add(new(path, $"Field '{field}' must be an array but was {array.ValueKind}.", DeploymentValidationCodes.WrongType));
            yield break;
        }

        var i = 0;
        foreach (var item in array.EnumerateArray())
        {
            var itemPath = $"{path}[{i}]";
            if (item.ValueKind == JsonValueKind.Object)
                yield return (item, itemPath);
            else
                errs.Add(new(itemPath, $"Each {itemNoun} must be a JSON object but was {item.ValueKind}.", DeploymentValidationCodes.NotAnObject));
            i++;
        }
    }

    internal static string? ReadRequiredString(JsonElement obj, string field, string path, List<DeploymentValidationError> errs)
    {
        if (!obj.TryGetProperty(field, out var el))
        {
            errs.Add(new(path, $"Required field '{field}' is missing.", DeploymentValidationCodes.MissingField));
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            errs.Add(new(path, $"Field '{field}' must be a string but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        var v = el.GetString();
        if (string.IsNullOrWhiteSpace(v))
        {
            errs.Add(new(path, $"Field '{field}' must not be empty.", DeploymentValidationCodes.MissingField));
            return null;
        }
        return RejectControlCharacters(v, field, path, errs);
    }

    internal static string? RejectControlCharacters(
        string? value, string field, string path, List<DeploymentValidationError> errs)
    {
        if (value is null)
        {
            return null;
        }

        for (var i = 0; i < value.Length; i++)
        {
            if (!char.IsControl(value[i]))
            {
                continue;
            }

            errs.Add(new(
                path,
                $"Field '{field}' contains a control character (U+{(int)value[i]:X4}) at position {i}.",
                DeploymentValidationCodes.ControlCharacterInString));
            return null;
        }

        return value;
    }

    internal static string? ReadOptionalStringChecked(JsonElement obj, string field, string path, List<DeploymentValidationError> errs)
    {
        if (!obj.TryGetProperty(field, out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.String)
        {
            errs.Add(new(path, $"Field '{field}' must be a string but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        return RejectControlCharacters(el.GetString(), field, path, errs);
    }

    internal static int? ReadRequiredInt(JsonElement obj, string field, string path, List<DeploymentValidationError> errs)
    {
        if (!obj.TryGetProperty(field, out var el))
        {
            errs.Add(new(path, $"Required field '{field}' is missing.", DeploymentValidationCodes.MissingField));
            return null;
        }
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var v))
        {
            errs.Add(new(path, $"Field '{field}' must be an integer but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        return v;
    }

    internal static bool ReadOptionalBoolChecked(JsonElement obj, string field, string path, List<DeploymentValidationError> errs)
    {
        if (!obj.TryGetProperty(field, out var el) || el.ValueKind == JsonValueKind.Null)
            return false;
        if (el.ValueKind == JsonValueKind.True)
            return true;
        if (el.ValueKind == JsonValueKind.False)
            return false;
        errs.Add(new(path, $"Field '{field}' must be a boolean but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
        return false;
    }

    internal static List<string> ReadStringArray(JsonElement obj, string field, string path, List<DeploymentValidationError> errs)
    {
        var list = new List<string>();
        if (!obj.TryGetProperty(field, out var el))
            return list;
        if (el.ValueKind != JsonValueKind.Array)
        {
            errs.Add(new(path, $"Field '{field}' must be an array but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return list;
        }
        var i = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
            {
                if (RejectControlCharacters(s, field, $"{path}[{i}]", errs) is { } checkedString)
                    list.Add(checkedString);
            }
            else
                errs.Add(new($"{path}[{i}]", $"Each entry of '{field}' must be a non-empty string but was {item.ValueKind}.", DeploymentValidationCodes.WrongType));
            i++;
        }
        return list;
    }

    internal static TValue ReadRequiredOpen<TValue>(
        JsonElement obj, string field, string path, List<DeploymentValidationError> errs,
        Func<string?, TValue?> map, TValue fallback, out bool read) where TValue : struct
    {
        read = false;
        if (!obj.TryGetProperty(field, out var el))
        {
            errs.Add(new(path, $"Required field '{field}' is missing.", DeploymentValidationCodes.MissingField));
            return fallback;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            errs.Add(new(path, $"Field '{field}' must be a string but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return fallback;
        }
        var raw = el.GetString();
        if (map(raw) is { } parsed)
        {
            read = true;
            return parsed;
        }

        errs.Add(new(
            path,
            string.IsNullOrWhiteSpace(raw)
                ? $"Field '{field}' must not be empty."
                : $"Unknown value '{raw}' for '{field}'.",
            string.IsNullOrWhiteSpace(raw) ? DeploymentValidationCodes.MissingField : DeploymentValidationCodes.UnknownEnumValue));
        return fallback;
    }

    internal static TEnum ReadRequiredEnum<TEnum>(
        JsonElement obj, string field, string path, List<DeploymentValidationError> errs,
        Func<string?, TEnum?> map, TEnum fallback) where TEnum : struct, Enum
    {
        if (!obj.TryGetProperty(field, out var el))
        {
            errs.Add(new(path, $"Required field '{field}' is missing.", DeploymentValidationCodes.MissingField));
            return fallback;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            errs.Add(new(path, $"Field '{field}' must be a string but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return fallback;
        }
        var raw = el.GetString();
        if (map(raw) is { } parsed)
            return parsed;
        errs.Add(new(path, $"Unknown value '{raw}' for '{field}'.", DeploymentValidationCodes.UnknownEnumValue));
        return fallback;
    }

    internal static TEnum ReadOptionalEnum<TEnum>(
        JsonElement obj, string field, string path, List<DeploymentValidationError> errs,
        Func<string?, TEnum?> map, TEnum fallback) where TEnum : struct, Enum
        => obj.TryGetProperty(field, out _) ? ReadRequiredEnum(obj, field, path, errs, map, fallback) : fallback;

    internal static bool TryGetObject(
        JsonElement parent, string field, string path, bool required,
        List<DeploymentValidationError> errs, out JsonElement obj)
    {
        if (!parent.TryGetProperty(field, out obj))
        {
            if (required)
                errs.Add(new(path, $"Required field '{field}' is missing.", DeploymentValidationCodes.MissingField));
            return false;
        }
        if (obj.ValueKind == JsonValueKind.Null)
        {
            if (required)
                errs.Add(new(path, $"Required field '{field}' must not be null.", DeploymentValidationCodes.MissingField));
            return false;
        }
        if (obj.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(path, $"Field '{field}' must be a JSON object but was {obj.ValueKind}.", DeploymentValidationCodes.WrongType));
            return false;
        }
        return true;
    }

    internal static void RejectUnknownKeys(JsonElement obj, string path, HashSet<string> allowed, List<DeploymentValidationError> errs)
    {
        if (obj.ValueKind != JsonValueKind.Object)
            return;
        foreach (var prop in obj.EnumerateObject())
        {
            if (!allowed.Contains(prop.Name))
                errs.Add(new($"{path}.{prop.Name}", $"Unknown key '{prop.Name}' — the deployment contract is closed.", DeploymentValidationCodes.UnknownKey));
        }
    }
}
