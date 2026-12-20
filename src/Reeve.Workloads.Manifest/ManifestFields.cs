using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Manifest;

internal static class ManifestFields
{
    internal const string DescriptionKey = "description";
    internal const string DisplayNameKey = "displayName";
    internal const string ProtocolKey = "protocol";
    internal const string ParameterKey = "parameter";
    internal const string MountPathKey = "mountPath";
    internal const string CriticalityKey = "criticality";

    internal static VolumeCriticality? ParseCriticality(string? s) => s switch
    {
        "cache" => VolumeCriticality.Cache,
        "recoverable" => VolumeCriticality.Recoverable,
        "critical" => VolumeCriticality.Critical,
        _ => null,
    };

    internal static ScratchMedium? ParseScratchMedium(string? s) => s switch
    {
        "memory" => ScratchMedium.Memory,
        "disk" => ScratchMedium.Disk,
        _ => null,
    };

    internal static string ParameterTypeName(WorkloadParameterType type) => type switch
    {
        WorkloadParameterType.Text => "text",
        WorkloadParameterType.Integer => "integer",
        WorkloadParameterType.Boolean => "boolean",
        WorkloadParameterType.Password => "password",
        WorkloadParameterType.Enum => "enum",
        WorkloadParameterType.DevicePath => "devicePath",
        WorkloadParameterType.NodeSelector => "nodeSelector",
        WorkloadParameterType.NetworkInterface => "networkInterface",
        WorkloadParameterType.StorageSize => "storageSize",
        WorkloadParameterType.StorageClass => "storageClass",
        WorkloadParameterType.HostPath => "hostPath",
        WorkloadParameterType.NetworkAttachment => "networkAttachment",
        _ => type.ToString(),
    };

    internal static bool IsValidPort(int port) => port is >= 1 and <= 65535;
}
