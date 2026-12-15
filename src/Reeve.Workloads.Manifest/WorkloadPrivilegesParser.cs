using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadPrivilegesParser
{
    private static readonly HashSet<string> PrivilegesKeys = new(StringComparer.Ordinal)
    {
        "capabilities", "privileged", "runAsRoot", "fsGroup", "hostDbus", "tunDevice", "callsBackendRest", "devices", "deviceResources", "hostPaths", "nodeLocalState",
    };
    private static readonly HashSet<string> DeviceKeys =
        new(StringComparer.Ordinal) { ParameterKey, "maxCount", "deviceKind", "group" };
    private static readonly HashSet<string> DeviceResourceKeys = new(StringComparer.Ordinal) { ParameterKey, DescriptionKey };
    private static readonly HashSet<string> HostPathKeys = new(StringComparer.Ordinal) { ParameterKey, MountPathKey, DescriptionKey };
    private static readonly HashSet<string> NodeLocalStateKeys = new(StringComparer.Ordinal) { "subdir", CriticalityKey, DescriptionKey };

    internal static WorkloadPrivileges? Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.privileges";
        if (!TryGetObject(wl, "privileges", path, required: false, errs, out var priv))
            return null;

        RejectUnknownKeys(priv, path, PrivilegesKeys, errs);

        var caps = ParseCapabilities(priv, path, errs);
        var devices = ParseDevices(priv, path, errs);
        var deviceResources = ParseDeviceResources(priv, path, errs);
        var hostPaths = ParseHostPaths(priv, path, errs);
        var nodeLocalState = ParseNodeLocalState(priv, path, errs);

        var errorsBeforeRunAsRoot = errs.Count;
        var runAsRoot = ReadOptionalBoolChecked(priv, "runAsRoot", $"{path}.runAsRoot", errs);
        if (!runAsRoot && errs.Count == errorsBeforeRunAsRoot)
            RejectCapabilitiesRequiringRunAsRoot(caps, path, errs);

        return new WorkloadPrivileges
        {
            Capabilities = caps,
            Privileged = ReadOptionalBoolChecked(priv, "privileged", $"{path}.privileged", errs),
            RunAsRoot = runAsRoot,
            FsGroup = ReadFsGroup(priv, $"{path}.fsGroup", errs),
            HostDbus = ReadOptionalBoolChecked(priv, "hostDbus", $"{path}.hostDbus", errs),
            TunDevice = ReadOptionalBoolChecked(priv, "tunDevice", $"{path}.tunDevice", errs),
            CallsBackendRest = ReadOptionalBoolChecked(priv, "callsBackendRest", $"{path}.callsBackendRest", errs),
            Devices = devices,
            DeviceResources = deviceResources,
            HostPaths = hostPaths,
            NodeLocalState = nodeLocalState,
        };
    }

    private static List<WorkloadCapability> ParseCapabilities(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        var caps = new List<WorkloadCapability>();
        if (!priv.TryGetProperty("capabilities", out var capsEl))
            return caps;
        if (capsEl.ValueKind != JsonValueKind.Array)
        {
            errs.Add(new($"{path}.capabilities", $"Field 'capabilities' must be an array but was {capsEl.ValueKind}.", DeploymentValidationCodes.WrongType));
            return caps;
        }

        var i = 0;
        var seen = new HashSet<WorkloadCapability>();
        foreach (var c in capsEl.EnumerateArray())
        {
            var cPath = $"{path}.capabilities[{i}]";
            if (c.ValueKind != JsonValueKind.String)
            {
                errs.Add(new(cPath, $"Each capability must be a string but was {c.ValueKind}.", DeploymentValidationCodes.WrongType));
            }
            else if (WorkloadCapabilityNames.Parse(c.GetString()) is { } cap)
            {
                if (!seen.Add(cap))
                    errs.Add(new($"{path}.capabilities", $"Duplicate capability '{c.GetString()}'.", DeploymentValidationCodes.DuplicateCapability));
                caps.Add(cap);
            }
            else
            {
                errs.Add(new(cPath, $"Unknown capability '{c.GetString()}'. Allowed: {WorkloadCapabilityNames.Allowed}.", DeploymentValidationCodes.UnknownEnumValue));
            }
            i++;
        }
        return caps;
    }

    private static List<WorkloadDevice> ParseDevices(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        var devices = new List<WorkloadDevice>();
        foreach (var (d, dPath) in ObjectItems(priv, "devices", $"{path}.devices", "device", errs))
            devices.Add(ParseDevice(d, dPath, errs));
        return devices;
    }

    private static WorkloadDevice ParseDevice(JsonElement d, string dPath, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(d, dPath, DeviceKeys, errs);

        var deviceParameter = ReadRequiredString(d, ParameterKey, $"{dPath}.parameter", errs) ?? string.Empty;

        var maxCount = 1;
        int? declaredMaxCount = null;
        if (d.TryGetProperty("maxCount", out var maxCountEl) && maxCountEl.ValueKind != JsonValueKind.Null)
        {
            declaredMaxCount = ReadRequiredInt(d, "maxCount", $"{dPath}.maxCount", errs);
            maxCount = declaredMaxCount ?? 0;
        }

        var kindText = ReadOptionalStringChecked(d, "deviceKind", $"{dPath}.deviceKind", errs);
        var groupText = ReadOptionalStringChecked(d, "group", $"{dPath}.group", errs);

        if (declaredMaxCount is { } declared && !IsValidDeviceMaxCount(declared))
            errs.Add(new($"{dPath}.maxCount", $"Device maxCount {declared} is out of range (1–8).", DeploymentValidationCodes.InvalidDeviceMaxCount));
        if (kindText is not null && ParseDeviceKind(kindText) is null)
            errs.Add(new($"{dPath}.deviceKind", $"Device kind '{kindText}' is not one of usb-serial, gpu-render, accelerator.", DeploymentValidationCodes.InvalidDeviceKind));
        if (groupText is not null && ParseDeviceGroup(groupText) is null)
            errs.Add(new($"{dPath}.group", $"Device group '{groupText}' must be 'none' or 'auto'.", DeploymentValidationCodes.InvalidDeviceGroup));

        return new WorkloadDevice
        {
            Parameter = deviceParameter,
            MaxCount = maxCount,
            DeviceKind = ParseDeviceKind(kindText),
            Group = ParseDeviceGroup(groupText) ?? WorkloadDeviceGroup.None,
        };
    }

    private static List<WorkloadDeviceResource> ParseDeviceResources(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        var resources = new List<WorkloadDeviceResource>();
        foreach (var (r, rPath) in ObjectItems(priv, "deviceResources", $"{path}.deviceResources", "device resource", errs))
        {
            RejectUnknownKeys(r, rPath, DeviceResourceKeys, errs);
            var parameter = ReadRequiredString(r, ParameterKey, $"{rPath}.parameter", errs) ?? string.Empty;
            resources.Add(new WorkloadDeviceResource
            {
                Parameter = parameter,
                Description = ReadOptionalStringChecked(r, DescriptionKey, $"{rPath}.description", errs),
            });
        }
        return resources;
    }

    private static List<WorkloadHostPath> ParseHostPaths(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        var hostPaths = new List<WorkloadHostPath>();
        var seenMountPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (hp, hpPath) in ObjectItems(priv, "hostPaths", $"{path}.hostPaths", "hostPath", errs))
            hostPaths.Add(ParseHostPath(hp, hpPath, path, seenMountPaths, errs));
        return hostPaths;
    }

    private static WorkloadHostPath ParseHostPath(
        JsonElement hp, string hpPath, string path, HashSet<string> seenMountPaths, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(hp, hpPath, HostPathKeys, errs);
        var parameter = ReadRequiredString(hp, ParameterKey, $"{hpPath}.parameter", errs) ?? string.Empty;
        var mountPath = ReadRequiredString(hp, MountPathKey, $"{hpPath}.mountPath", errs) ?? string.Empty;

        if (!string.IsNullOrEmpty(mountPath) && mountPath[0] != '/')
            errs.Add(new($"{hpPath}.mountPath", $"hostPaths mountPath '{mountPath}' must be an absolute path.", DeploymentValidationCodes.InvalidHostPathMountPath));
        if (!string.IsNullOrEmpty(mountPath) && !seenMountPaths.Add(mountPath))
            errs.Add(new($"{path}.hostPaths", $"Duplicate hostPaths mountPath '{mountPath}'.", DeploymentValidationCodes.DuplicateHostPathMountPath));

        return new WorkloadHostPath
        {
            Parameter = parameter,
            MountPath = mountPath,
            Description = ReadOptionalStringChecked(hp, DescriptionKey, $"{hpPath}.description", errs),
        };
    }

    private static NodeLocalState? ParseNodeLocalState(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        var nlsPath = $"{path}.nodeLocalState";
        if (!TryGetObject(priv, "nodeLocalState", nlsPath, required: false, errs, out var nls))
            return null;

        RejectUnknownKeys(nls, nlsPath, NodeLocalStateKeys, errs);
        var subdir = ReadRequiredString(nls, "subdir", $"{nlsPath}.subdir", errs) ?? string.Empty;

        if (!string.IsNullOrEmpty(subdir) && !WorkloadPathPolicy.IsSafeRelativeSubdir(subdir))
        {
            errs.Add(new(
                $"{nlsPath}.subdir",
                $"nodeLocalState.subdir '{subdir}' must be a safe relative path (no leading '/', no '..' segment).",
                DeploymentValidationCodes.InvalidNodeLocalSubdir));
        }

        return new NodeLocalState
        {
            Subdir = subdir,
            Criticality = ReadRequiredEnum(nls, CriticalityKey, $"{nlsPath}.criticality", errs, ParseCriticality, VolumeCriticality.Cache),
            Description = ReadOptionalStringChecked(nls, DescriptionKey, $"{nlsPath}.description", errs),
        };
    }

    private static void RejectCapabilitiesRequiringRunAsRoot(
        List<WorkloadCapability> caps, string path, List<DeploymentValidationError> errs)
    {
        foreach (var cap in caps.Where(WorkloadCapabilityNames.RequiresRunAsRoot).Distinct())
        {
            errs.Add(new(
                $"{path}.capabilities",
                $"Capability '{WorkloadCapabilityNames.Wire(cap)}' is accepted only with privileges.runAsRoot: it is for a workload that starts as root and switches its other processes to an unprivileged user.",
                DeploymentValidationCodes.CapabilityRequiresRunAsRoot));
        }
    }

    private static int? ReadFsGroup(JsonElement priv, string path, List<DeploymentValidationError> errs)
    {
        if (!priv.TryGetProperty("fsGroup", out var el) || el.ValueKind == JsonValueKind.Null)
            return null;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var gid))
        {
            errs.Add(new(path, $"Field 'fsGroup' must be an integer but was {el.ValueKind}.", DeploymentValidationCodes.WrongType));
            return null;
        }

        if (gid is < 1 or > 65534)
        {
            errs.Add(new(path, $"privileges.fsGroup {gid} is out of range (1–65534); group 0 is root's.", DeploymentValidationCodes.InvalidFsGroup));
            return null;
        }

        return gid;
    }

    private static bool IsValidDeviceMaxCount(int maxCount) => maxCount is >= 1 and <= 8;

    private static WorkloadDeviceKind? ParseDeviceKind(string? s) => s switch
    {
        "usb-serial" => WorkloadDeviceKind.UsbSerial,
        "gpu-render" => WorkloadDeviceKind.GpuRender,
        "accelerator" => WorkloadDeviceKind.Accelerator,
        _ => null,
    };

    private static WorkloadDeviceGroup? ParseDeviceGroup(string? s) => s switch
    {
        "auto" => WorkloadDeviceGroup.Auto,
        "none" => WorkloadDeviceGroup.None,
        _ => null,
    };
}
