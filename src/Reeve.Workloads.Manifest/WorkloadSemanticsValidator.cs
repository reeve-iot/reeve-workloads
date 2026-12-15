using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using static Reeve.Workloads.Manifest.ManifestFields;

namespace Reeve.Workloads.Manifest;

internal sealed class WorkloadSemanticsValidator
{
    private static readonly ParameterSlot DeviceSlot = new(
        "device", WorkloadParameterType.DevicePath, " (its value is constrained to /dev/**)",
        "and cannot back a host device",
        DeploymentValidationCodes.DeviceParameterNotDevicePath, DeploymentValidationCodes.UndeclaredParameterReference,
        DeploymentValidationCodes.DuplicateDeviceParameter);

    private static readonly ParameterSlot HostPathSlot = new(
        "hostPaths", WorkloadParameterType.HostPath,
        " (its value is constrained to /sys/**, /proc/**, /run/**, /var/run/**, /dev/serial, or /dev/dri)",
        "and cannot back a host mount",
        DeploymentValidationCodes.HostPathParameterNotHostPath, DeploymentValidationCodes.UndeclaredParameterReference,
        DuplicateCode: null);

    private static readonly ParameterSlot NetworkAttachmentSlot = new(
        "network attachment", WorkloadParameterType.NetworkAttachment, "",
        "and cannot back an attachment",
        DeploymentValidationCodes.NetworkAttachmentParameterType, DeploymentValidationCodes.NetworkAttachmentParameterMissing,
        DeploymentValidationCodes.NetworkAttachmentDuplicateParameter);

    private static readonly ParameterSlot DeviceResourceSlot = new(
        "device resource", WorkloadParameterType.Text, " (it carries the device plugin's extended resource name)",
        "with fixed semantics and cannot carry an extended resource name",
        DeploymentValidationCodes.DeviceResourceParameterNotText, DeploymentValidationCodes.UndeclaredParameterReference,
        DeploymentValidationCodes.DuplicateDeviceResource);

    private static readonly ParameterSlot ConfigMapSlot = new(
        "configMapMount", WorkloadParameterType.Text, " (it carries the operator-created ConfigMap's name)",
        "with fixed semantics and cannot carry a ConfigMap name",
        DeploymentValidationCodes.ConfigMapParameterNotText, DeploymentValidationCodes.UndeclaredParameterReference,
        DuplicateCode: null);

    private readonly WorkloadManifest workload;
    private readonly string path;
    private readonly List<DeploymentValidationError> errs;
    private readonly Dictionary<string, WorkloadParameterType> reserved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (WorkloadParameter Param, int Index)> declaredByName = new(StringComparer.Ordinal);

    private WorkloadSemanticsValidator(WorkloadManifest workload, string path, List<DeploymentValidationError> errs)
    {
        this.workload = workload;
        this.path = path;
        this.errs = errs;

        foreach (var (name, type) in WorkloadReservedParameters.For(workload))
            reserved.TryAdd(name, type);

        for (var i = 0; i < workload.Parameters.Count; i++)
        {
            var p = workload.Parameters[i];
            if (!string.IsNullOrEmpty(p.Name))
                declaredByName.TryAdd(p.Name, (p, i));
        }
    }

    internal static void Validate(
        WorkloadManifest wl, JsonElement wlEl, string path,
        HashSet<string> siblingIds, HashSet<string> bootstrapKeys, List<DeploymentValidationError> errs)
    {
        if (wlEl.ValueKind != JsonValueKind.Object)
            return;

        ValidateVolumeOwnership(wl, path, errs);
        ValidateScanHealth(wl, path, errs);
        ValidateExternalPorts(wl, path, errs);

        var validator = new WorkloadSemanticsValidator(wl, path, errs);
        validator.ValidateDeclaredParameters();
        ParameterSwitchesValidator.Validate(wl, path, errs);
        validator.ValidateSlotReferences(
            wl.Privileges?.Devices.Select(d => d.Parameter) ?? [], $"{path}.privileges.devices", DeviceSlot);
        validator.ValidateSlotReferences(
            wl.Privileges?.HostPaths.Select(h => h.Parameter) ?? [], $"{path}.privileges.hostPaths", HostPathSlot);
        validator.ValidateSlotReferences(
            wl.Privileges?.DeviceResources.Select(r => r.Parameter) ?? [], $"{path}.privileges.deviceResources", DeviceResourceSlot);
        validator.RefuseDeviceResourceDefaults();
        validator.ValidateSlotReferences(
            wl.Network?.Attachments.Select(a => a.Parameter) ?? [], $"{path}.network.attachments", NetworkAttachmentSlot);
        validator.ValidateConfigMapReferences();
        validator.ValidateEnvSources(siblingIds, bootstrapKeys);
    }

    private static void ValidateScanHealth(WorkloadManifest wl, string path, List<DeploymentValidationError> errs)
    {
        if (wl.Kind == WorkloadKind.ScanPerNode && wl.Health.Mode == WorkloadHealthMode.Http)
        {
            errs.Add(new(
                $"{path}.health.mode",
                "kind 'scan-per-node' runs each scan to completion, so health.mode 'http' has nothing to probe; use 'container' health.",
                DeploymentValidationCodes.InvalidHealthShape));
        }
    }

    private static void ValidateExternalPorts(WorkloadManifest wl, string path, List<DeploymentValidationError> errs)
    {
        var ports = wl.Network?.Ports ?? [];
        for (var i = 0; i < ports.Count; i++)
        {
            if (!ports[i].External)
                continue;

            if (wl.Kind == WorkloadKind.ScanPerNode)
            {
                errs.Add(new(
                    $"{path}.network.ports[{i}].external",
                    "kind 'scan-per-node' runs each scan to completion, so it has nothing to publish outside; remove 'external'.",
                    DeploymentValidationCodes.InvalidPort));
            }
            else if (string.IsNullOrEmpty(ports[i].Name))
            {
                errs.Add(new(
                    $"{path}.network.ports[{i}].external",
                    "an external port needs a name: the Service that publishes it names each of its ports.",
                    DeploymentValidationCodes.InvalidPort));
            }
        }
    }

    private static void ValidateVolumeOwnership(WorkloadManifest wl, string path, List<DeploymentValidationError> errs)
    {
        if ((wl.Kind == WorkloadKind.PerNode || wl.Kind == WorkloadKind.ScanPerNode) && wl.Volumes.Count > 0)
        {
            errs.Add(new(
                $"{path}.volumes",
                "kind 'per-node' forbids volumes[] (a DaemonSet cannot share one RWO PVC across nodes; use privileges.nodeLocalState).",
                DeploymentValidationCodes.PerNodeVolumesForbidden));
        }

        if (wl.Privileges?.FsGroup is not null && wl.Volumes.Count == 0)
        {
            errs.Add(new(
                $"{path}.privileges.fsGroup",
                "privileges.fsGroup owns the volumes[] declared by the workload, and there are none.",
                DeploymentValidationCodes.FsGroupWithoutVolumes));
        }
    }

    private void ValidateDeclaredParameters()
    {
        for (var i = 0; i < workload.Parameters.Count; i++)
        {
            var p = workload.Parameters[i];
            if (string.IsNullOrEmpty(p.Name))
                continue;

            if (reserved.TryGetValue(p.Name, out var reservedType))
                ReservedParameterRules.Validate(workload, p, reservedType, i, path, errs);

            if (string.Equals(p.Name, "dbusHostPath", StringComparison.Ordinal)
                && p.Default is { } dbusDefault && !WorkloadPathPolicy.IsAllowedDbusPath(dbusDefault))
            {
                errs.Add(new(
                    $"{path}.parameters[{i}].default",
                    $"dbusHostPath default '{dbusDefault}' must be under /run/** or /var/run/**, {WorkloadHostPathRefusal.Display} (a manifest cannot widen the mount).",
                    DeploymentValidationCodes.DisallowedPathPrefix));
            }
        }
    }

    private void ValidateSlotReferences(IEnumerable<string> parameters, string listPath, ParameterSlot slot)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var param in parameters)
        {
            if (!string.IsNullOrEmpty(param))
            {
                CheckSlotParameter(param, $"{listPath}[{i}].parameter", slot);
                if (slot.DuplicateCode is { } duplicateCode && !seen.Add(param))
                    errs.Add(new(listPath, $"Duplicate {slot.Noun} parameter '{param}'.", duplicateCode));
            }
            i++;
        }
    }

    private void RefuseDeviceResourceDefaults()
    {
        foreach (var slot in workload.Privileges?.DeviceResources ?? [])
        {
            if (!string.IsNullOrEmpty(slot.Parameter)
                && declaredByName.TryGetValue(slot.Parameter, out var decl)
                && decl.Param.Type == WorkloadParameterType.Text
                && !string.IsNullOrWhiteSpace(decl.Param.Default))
            {
                errs.Add(new(
                    $"{path}.parameters[{decl.Index}].default",
                    $"device resource parameter '{slot.Parameter}' may not declare a default: which device plugin grants the device is the operator's choice.",
                    DeploymentValidationCodes.DeviceResourceParameterDefault));
            }
        }
    }

    private void ValidateConfigMapReferences()
    {
        for (var i = 0; i < workload.ConfigMapMounts.Count; i++)
        {
            var param = workload.ConfigMapMounts[i].Parameter;
            if (string.IsNullOrEmpty(param))
                continue;

            if (CheckSlotParameter(param, $"{path}.configMapMount[{i}].parameter", ConfigMapSlot) is { } decl
                && !string.IsNullOrWhiteSpace(decl.Param.Default))
            {
                errs.Add(new(
                    $"{path}.parameters[{decl.Index}].default",
                    $"configMapMount parameter '{param}' may not declare a default: the ConfigMap is one the operator creates and names.",
                    DeploymentValidationCodes.ConfigMapParameterDefault));
            }
        }
    }

    private (WorkloadParameter Param, int Index)? CheckSlotParameter(string param, string slotPath, ParameterSlot slot)
    {
        if (declaredByName.TryGetValue(param, out var decl))
        {
            if (decl.Param.Type == slot.Type)
                return decl;
            errs.Add(new(slotPath, slot.WrongTypeMessage(param, decl.Param.Type), slot.TypeCode));
        }
        else if (reserved.ContainsKey(param))
        {
            errs.Add(new(slotPath, slot.ReservedMessage(param), slot.TypeCode));
        }
        else
        {
            errs.Add(new(slotPath, slot.UndeclaredMessage(param), slot.UndeclaredCode));
        }

        return null;
    }

    private void ValidateEnvSources(HashSet<string> siblingIds, HashSet<string> bootstrapKeys)
    {
        var multiDeviceSlots = MultiDeviceSlots();
        for (var i = 0; i < workload.Env.Count; i++)
        {
            var from = workload.Env[i].From;
            var fromPath = $"{path}.env[{i}].from";
            if (string.IsNullOrEmpty(from))
                continue;

            if (from.StartsWith("parameter:", StringComparison.Ordinal))
                ValidateParameterSource(from["parameter:".Length..], fromPath, multiDeviceSlots);
            else if (from.StartsWith("bootstrap:", StringComparison.Ordinal))
                ValidateBootstrapKey(from["bootstrap:".Length..], fromPath, siblingIds, bootstrapKeys, errs);
            else if (!from.StartsWith("literal:", StringComparison.Ordinal))
                errs.Add(new(fromPath, $"env.from '{from}' must start with 'parameter:', 'bootstrap:' or 'literal:'.", DeploymentValidationCodes.InvalidEnvSource));
        }
    }

    private Dictionary<string, int> MultiDeviceSlots()
    {
        var multiDeviceSlots = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var device in workload.Privileges?.Devices ?? [])
        {
            if (!string.IsNullOrEmpty(device.Parameter) && device.MaxCount > 1)
                multiDeviceSlots[device.Parameter] = device.MaxCount;
        }
        return multiDeviceSlots;
    }

    private void ValidateParameterSource(string name, string fromPath, Dictionary<string, int> multiDeviceSlots)
    {
        if (multiDeviceSlots.TryGetValue(name, out var maxCount))
            errs.Add(new(
                fromPath,
                $"env cannot bind to 'parameter:{name}': it backs a device slot with maxCount {maxCount}, so the declared key binds no device — "
                + $"the chosen paths live only in the synthesized '{name}[0]'…'{name}[{maxCount - 1}]' keys, which the renderer reads instead, and this variable would be empty. "
                + "Declare a separate parameter for the value the workload needs, or set maxCount to 1.",
                DeploymentValidationCodes.EnvBoundToMultiDeviceSlot));
        else if (!declaredByName.ContainsKey(name) && !reserved.ContainsKey(name))
            errs.Add(new(fromPath, $"env references undeclared parameter '{name}'.", DeploymentValidationCodes.UndeclaredParameterReference));
    }

    private static void ValidateBootstrapKey(
        string key, string fromPath, HashSet<string> siblingIds, HashSet<string> bootstrapKeys, List<DeploymentValidationError> errs)
    {
        if (key.StartsWith("workloadHost:", StringComparison.Ordinal))
        {
            var sibling = key["workloadHost:".Length..];
            if (!siblingIds.Contains(sibling))
                errs.Add(new(fromPath, $"bootstrap:workloadHost:{sibling} references a workload not declared in this deployment.", DeploymentValidationCodes.UnknownBootstrapKey));
            return;
        }
        if (!bootstrapKeys.Contains(key))
        {
            errs.Add(new(
                fromPath,
                $"bootstrap key '{key}' is not one the library or a registered extension validator declares. Declared keys: "
                + $"{string.Join(", ", bootstrapKeys.Order(StringComparer.Ordinal))}, workloadHost:<id>.",
                DeploymentValidationCodes.UnknownBootstrapKey));
        }
    }

    private sealed record ParameterSlot(
        string Noun, WorkloadParameterType Type, string TypeNote, string ReservedUse,
        string TypeCode, string UndeclaredCode, string? DuplicateCode)
    {
        public string WrongTypeMessage(string param, WorkloadParameterType declaredType)
            => $"{Noun} parameter '{param}' must be a declared parameter of type '{ParameterTypeName(Type)}'{TypeNote}; it is declared as '{ParameterTypeName(declaredType)}'.";

        public string ReservedMessage(string param)
            => $"{Noun} parameter '{param}' is a reserved synthesized name {ReservedUse}; declare a '{ParameterTypeName(Type)}' parameter instead.";

        public string UndeclaredMessage(string param)
            => $"{Noun} references undeclared parameter '{param}'.";
    }
}
