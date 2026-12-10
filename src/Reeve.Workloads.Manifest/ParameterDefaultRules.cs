using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using static Reeve.Workloads.Manifest.ManifestFields;

namespace Reeve.Workloads.Manifest;

internal static class ParameterDefaultRules
{
    internal static void Validate(
        WorkloadParameterType type, string name, string defaultValue, JsonValueKind kind, bool isIntegerNumber,
        List<string>? enumValues, string path, List<DeploymentValidationError> errs)
    {
        if (!KindFits(type, kind, isIntegerNumber))
        {
            errs.Add(new(path, $"parameter '{name}' default '{defaultValue}' is not a valid default for a '{ParameterTypeName(type)}' parameter.", DeploymentValidationCodes.InvalidParameterDefault));
            return;
        }

        if (ValueViolation(type, name, defaultValue, enumValues) is { } violation)
            errs.Add(new(path, violation.Message, violation.Code));
    }

    private static bool KindFits(WorkloadParameterType type, JsonValueKind kind, bool isIntegerNumber) => type switch
    {
        WorkloadParameterType.Integer => kind == JsonValueKind.Number && isIntegerNumber,
        WorkloadParameterType.Boolean => kind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.String,
        _ => kind == JsonValueKind.String,
    };

    private static (string Message, string Code)? ValueViolation(
        WorkloadParameterType type, string name, string defaultValue, List<string>? enumValues) => type switch
    {
        WorkloadParameterType.Enum when enumValues is { Count: > 0 } && !enumValues.Contains(defaultValue, StringComparer.Ordinal)
            => ($"parameter '{name}' default '{defaultValue}' is not one of its enumValues.", DeploymentValidationCodes.InvalidParameterDefault),
        WorkloadParameterType.DevicePath when !WorkloadPathPolicy.IsAllowedDevicePath(defaultValue)
            => ($"parameter '{name}' devicePath default '{defaultValue}' must be under /dev/**.", DeploymentValidationCodes.DisallowedPathPrefix),
        WorkloadParameterType.HostPath when !WorkloadPathPolicy.IsAllowedHostInspectPath(defaultValue)
            => ($"parameter '{name}' hostPath default '{defaultValue}' must be under /sys/**, /proc/**, /run/**, /var/run/**, /dev/serial, or /dev/dri, {WorkloadHostPathRefusal.Display}.", DeploymentValidationCodes.DisallowedPathPrefix),
        WorkloadParameterType.Boolean when !bool.TryParse(defaultValue, out _)
            => ($"parameter '{name}' boolean default '{defaultValue}' is not a valid boolean (true/false).", DeploymentValidationCodes.InvalidParameterDefault),
        WorkloadParameterType.StorageSize when !WorkloadPathPolicy.IsValidQuantity(defaultValue)
            => ($"parameter '{name}' storageSize default '{defaultValue}' is not a valid Kubernetes quantity (e.g. 64Mi, 1Gi).", DeploymentValidationCodes.InvalidParameterDefault),
        WorkloadParameterType.Password when defaultValue.StartsWith("ref:", StringComparison.Ordinal)
                                            || defaultValue.StartsWith("enc:v1:", StringComparison.Ordinal)
            => ($"parameter '{name}' may not declare a password default starting with 'ref:' or 'enc:v1:': a secret reference or stored ciphertext is the operator's to enter, never the manifest's.", DeploymentValidationCodes.InvalidParameterDefault),
        WorkloadParameterType.NetworkAttachment when !string.IsNullOrWhiteSpace(defaultValue)
            => ($"parameter '{name}' may not declare a networkAttachment default '{defaultValue}': the network a workload attaches to is the operator's to name.", DeploymentValidationCodes.InvalidNetworkAttachmentValue),
        _ => null,
    };
}
