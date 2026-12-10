using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadParametersParser
{
    private static readonly HashSet<string> ParameterKeys = new(StringComparer.Ordinal)
    {
        "name", "type", DisplayNameKey, DescriptionKey, "required", "default", "enumValues", "hint", "section",
        "widget", "enumLabels", "reveals",
    };

    internal static List<WorkloadParameter> Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.parameters";
        var list = new List<WorkloadParameter>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (p, pPath) in ObjectItems(wl, "parameters", path, "parameter", errs))
            list.Add(ParseParameter(p, pPath, path, seenNames, errs));
        return list;
    }

    private static WorkloadParameter ParseParameter(
        JsonElement p, string pPath, string path, HashSet<string> seenNames, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(p, pPath, ParameterKeys, errs);

        var enumValues = ReadEnumValues(p, pPath, errs);

        var name = ReadRequiredString(p, "name", $"{pPath}.name", errs) ?? string.Empty;
        var type = ReadRequiredEnum(p, "type", $"{pPath}.type", errs, ParseParameterType, WorkloadParameterType.Text);

        var defaultRead = ReadDefaultValue(p, $"{pPath}.default", errs);
        var defaultValue = defaultRead.Value;

        if (!string.IsNullOrEmpty(name) && !seenNames.Add(name))
            errs.Add(new(path, $"Duplicate parameter name '{name}'.", DeploymentValidationCodes.DuplicateParameterName));

        if (!string.IsNullOrEmpty(name) && name.AsSpan().IndexOfAny('[', ']', ':') >= 0)
            errs.Add(new($"{pPath}.name",
                $"Parameter name '{name}' may not contain '[', ']' or ':' — those are reserved for synthesized keys.",
                DeploymentValidationCodes.InvalidParameterName));

        if (type == WorkloadParameterType.Enum && (enumValues is null || enumValues.Count == 0))
            errs.Add(new(pPath, $"parameter '{name}' of type 'enum' must supply non-empty 'enumValues'.", DeploymentValidationCodes.MissingEnumValues));

        if (defaultRead.HasScalar && defaultValue is not null)
            ParameterDefaultRules.Validate(type, name, defaultValue, defaultRead.Kind, defaultRead.IsIntegerNumber, enumValues, $"{pPath}.default", errs);

        var widget = ReadOptionalWidget(p, $"{pPath}.widget", errs);
        var enumLabels = ReadEnumLabels(p, $"{pPath}.enumLabels", errs);
        var reveals = ReadReveals(p, $"{pPath}.reveals", errs);
        ValidateSwitchKeys(name, type, enumValues, widget, enumLabels, reveals, pPath, errs);

        return new WorkloadParameter
        {
            Name = name,
            Type = type,
            DisplayName = ReadOptionalStringChecked(p, DisplayNameKey, $"{pPath}.displayName", errs),
            Description = ReadOptionalStringChecked(p, DescriptionKey, $"{pPath}.description", errs),
            Required = ReadOptionalBoolChecked(p, "required", $"{pPath}.required", errs),
            Default = defaultValue,
            EnumValues = enumValues,
            Hint = ReadOptionalStringChecked(p, "hint", $"{pPath}.hint", errs),
            Section = NormalizeSection(ReadOptionalStringChecked(p, "section", $"{pPath}.section", errs)),
            Widget = widget,
            EnumLabels = enumLabels,
            Reveals = reveals,
        };
    }

    private static List<string>? ReadEnumValues(JsonElement p, string pPath, List<DeploymentValidationError> errs)
    {
        if (!p.TryGetProperty("enumValues", out var evEl))
            return null;
        if (evEl.ValueKind != JsonValueKind.Array)
        {
            errs.Add(new($"{pPath}.enumValues", $"Field 'enumValues' must be an array but was {evEl.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        return ReadStringArray(p, "enumValues", $"{pPath}.enumValues", errs);
    }

    private readonly record struct DefaultRead(bool HasScalar, string? Value, JsonValueKind Kind, bool IsIntegerNumber);

    private static DefaultRead ReadDefaultValue(JsonElement obj, string path, List<DeploymentValidationError> errs)
    {
        if (!obj.TryGetProperty("default", out var el))
            return new DefaultRead(false, null, JsonValueKind.Undefined, false);

        switch (el.ValueKind)
        {
            case JsonValueKind.Null:
                return new DefaultRead(false, null, JsonValueKind.Null, false);
            case JsonValueKind.String:
                return new DefaultRead(true, el.GetString(), JsonValueKind.String, false);
            case JsonValueKind.Number:
                return new DefaultRead(true, el.GetRawText(), JsonValueKind.Number, el.TryGetInt64(out _));
            case JsonValueKind.True:
                return new DefaultRead(true, "true", JsonValueKind.True, false);
            case JsonValueKind.False:
                return new DefaultRead(true, "false", JsonValueKind.False, false);
            default:
                errs.Add(new(path, $"parameter 'default' must be a string, integer, boolean, or null but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
                return new DefaultRead(false, null, el.ValueKind, false);
        }
    }

    private static string? NormalizeSection(string? raw)
    {
        if (raw is null) return null;
        var trimmed = raw.Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }

    private static WorkloadParameterWidget? ReadOptionalWidget(JsonElement p, string path, List<DeploymentValidationError> errs)
    {
        if (!p.TryGetProperty("widget", out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.String)
        {
            errs.Add(new(path, $"Field 'widget' must be a string but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        var raw = el.GetString();
        WorkloadParameterWidget? widget = raw switch { "select" => WorkloadParameterWidget.Select, "radio" => WorkloadParameterWidget.Radio, _ => null };
        if (widget is null) errs.Add(new(path, $"Unknown value '{raw}' for 'widget'; expected 'select' or 'radio'.", DeploymentValidationCodes.UnknownEnumValue));
        return widget;
    }

    private static Dictionary<string, string>? ReadEnumLabels(JsonElement p, string path, List<DeploymentValidationError> errs)
    {
        if (!p.TryGetProperty("enumLabels", out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(path, $"Field 'enumLabels' must be a JSON object but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in el.EnumerateObject())
        {
            var entryPath = $"{path}.{entry.Name}";
            if (entry.Value.ValueKind != JsonValueKind.String)
            {
                errs.Add(new(entryPath, $"The label for '{entry.Name}' must be a non-empty string but was {entry.Value.ValueKind}.", DeploymentValidationCodes.WrongType));
                continue;
            }
            if (string.IsNullOrWhiteSpace(entry.Value.GetString()))
            {
                errs.Add(new(entryPath, $"The label for '{entry.Name}' must be a non-blank string.", DeploymentValidationCodes.WrongType));
                continue;
            }
            if (RejectControlCharacters(entry.Value.GetString(), "enumLabels", entryPath, errs) is { } label) labels[entry.Name] = label;
        }
        return labels;
    }

    private static Dictionary<string, IReadOnlyList<string>>? ReadReveals(JsonElement p, string path, List<DeploymentValidationError> errs)
    {
        if (!p.TryGetProperty("reveals", out var el) || el.ValueKind == JsonValueKind.Null) return null;
        if (el.ValueKind != JsonValueKind.Object)
        {
            errs.Add(new(path, $"Field 'reveals' must be a JSON object but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }
        var reveals = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var entry in el.EnumerateObject())
        {
            var entryPath = $"{path}.{entry.Name}";
            if (entry.Value.ValueKind != JsonValueKind.Array)
            {
                errs.Add(new(entryPath, $"Value for reveals key '{entry.Name}' must be an array but was {entry.Value.ValueKind}.", DeploymentValidationCodes.WrongType));
                continue;
            }
            var sections = new List<string>();
            var i = 0;
            foreach (var item in entry.Value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } section && !string.IsNullOrWhiteSpace(section))
                    sections.Add(NormalizeSection(section)!);
                else
                    errs.Add(new($"{entryPath}[{i}]", $"Each section in reveals key '{entry.Name}' must be a non-blank string but was {item.ValueKind}.", DeploymentValidationCodes.WrongType));
                i++;
            }
            reveals[entry.Name] = sections;
        }
        return reveals;
    }

    private static void ValidateSwitchKeys(string name, WorkloadParameterType type, IReadOnlyList<string>? enumValues,
        WorkloadParameterWidget? widget, IReadOnlyDictionary<string, string>? enumLabels,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? reveals, string pPath, List<DeploymentValidationError> errs)
    {
        if (type != WorkloadParameterType.Enum)
        {
            foreach (var (key, present) in new[] { ("widget", widget is not null), ("enumLabels", enumLabels is not null), ("reveals", reveals is not null) })
                if (present) errs.Add(new($"{pPath}.{key}", $"parameter '{name}' of type '{ParameterTypeName(type)}' may not declare '{key}'; it belongs to 'enum' parameters only.", DeploymentValidationCodes.SwitchKeyOnNonEnumParameter));
            return;
        }
        if (enumValues is not { Count: > 0 }) return;
        RejectKeysOutsideEnumValues(name, "enumLabels", enumLabels?.Keys, enumValues, pPath, errs);
        RejectKeysOutsideEnumValues(name, "reveals", reveals?.Keys, enumValues, pPath, errs);
    }

    private static void RejectKeysOutsideEnumValues(string name, string field, IEnumerable<string>? keys,
        IReadOnlyList<string> enumValues, string pPath, List<DeploymentValidationError> errs)
    {
        foreach (var key in keys ?? [])
            if (!enumValues.Contains(key, StringComparer.Ordinal))
                errs.Add(new($"{pPath}.{field}.{key}", $"parameter '{name}' {field} key '{key}' is not one of its enumValues.", DeploymentValidationCodes.SwitchKeyNotAnEnumValue));
    }

    private static WorkloadParameterType? ParseParameterType(string? s) => s switch
    {
        "text" => WorkloadParameterType.Text,
        "integer" => WorkloadParameterType.Integer,
        "boolean" => WorkloadParameterType.Boolean,
        "password" => WorkloadParameterType.Password,
        "enum" => WorkloadParameterType.Enum,
        "devicePath" => WorkloadParameterType.DevicePath,
        "nodeSelector" => WorkloadParameterType.NodeSelector,
        "networkInterface" => WorkloadParameterType.NetworkInterface,
        "storageSize" => WorkloadParameterType.StorageSize,
        "storageClass" => WorkloadParameterType.StorageClass,
        "hostPath" => WorkloadParameterType.HostPath,
        "networkAttachment" => WorkloadParameterType.NetworkAttachment,
        _ => null,
    };
}
