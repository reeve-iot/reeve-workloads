using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Network;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.Network;

namespace Reeve.Workloads.Domain.DesiredSpec;

/// <summary>Pure resolution of a workload's install-time parameters into a name→value map (feeds both the
/// desired spec and WorkloadPrivilegeRequirements). Resolved path and network values are re-validated here, fail-closed, against the OPERATOR's input — manifest parsing only ever checks the author's declared default.</summary>
public static partial class WorkloadParameterResolver
{
    /// <summary>Resolves a workload's parameters against operator values for the given provider, returning
    /// the fully-resolved set (declared + reserved). A value may be null for an optional parameter with no default and no operator value.</summary>
    public static IReadOnlyDictionary<string, string?> Resolve(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> operatorValues,
        WorkloadProviderDescriptor provider)
        => ResolveCore(workload, operatorValues, provider, enforcePolicies: true, passwordNames: null);

    internal static IReadOnlyDictionary<string, string?> Resolve(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> operatorValues,
        WorkloadProviderDescriptor provider,
        IReadOnlySet<string> passwordNames)
        => ResolveCore(workload, operatorValues, provider, enforcePolicies: true, passwordNames);

    internal static IReadOnlyDictionary<string, string?> ResolveForStoredSpec(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> operatorValues,
        WorkloadProviderDescriptor provider)
        => ResolveCore(workload, operatorValues, provider, enforcePolicies: false, passwordNames: null);

    private static Dictionary<string, string?> ResolveCore(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> operatorValues,
        WorkloadProviderDescriptor provider,
        bool enforcePolicies,
        IReadOnlySet<string>? passwordNames)
    {
        ArgumentNullException.ThrowIfNull(workload);
        ArgumentNullException.ThrowIfNull(operatorValues);

        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);

        var declaredNames = ResolveDeclared(workload, operatorValues, resolved);
        ResolveReserved(workload, provider, operatorValues, declaredNames, resolved);

        if (workload.Privileges is { } priv)
            ResolveDeviceIndexed(workload, priv, operatorValues, resolved);

        if (workload.Privileges is { } gidPriv)
            ResolveDeviceGroupIds(gidPriv, operatorValues, resolved);

        if (enforcePolicies)
        {
            EnforceWithoutPasswordValues(
                workload, resolved, provider,
                passwordNames ?? workload.Parameters
                    .Where(p => p.Type == WorkloadParameterType.Password)
                    .Select(p => p.Name)
                    .ToHashSet(StringComparer.Ordinal));
        }

        return resolved;
    }

    private static void EnforceWithoutPasswordValues(
        WorkloadManifest workload,
        Dictionary<string, string?> resolved,
        WorkloadProviderDescriptor provider,
        IReadOnlySet<string> passwordNames)
    {
        try
        {
            EnforcePathPolicies(workload, resolved);

            EnforceNetworkAttachmentGrammar(workload, resolved, provider);
            EnforceUserNamespace(resolved);
            EnforceAppArmorProfile(resolved);
            EnforceRunAs(resolved, provider);
            EnforceBoolean(resolved, ReadOnlyRootFilesystemParameterName);
            if (workload.Kind == WorkloadKind.Service)
            {
                EnforceReplicas(resolved);
            }

            EnforceHostPorts(workload, resolved);
            EnforceExternalService(workload, resolved);
            EnforceDeviceResources(workload, resolved);
            EnforceConfigMapNames(workload, resolved);
        }
        catch (WorkloadParameterResolutionException ex) when (passwordNames.Contains(ex.ParameterName))
        {
            throw new WorkloadParameterResolutionException(
                ex.ParameterName,
                "the value of this password parameter violates the policy of the slot it feeds; the value is not shown.");
        }
    }

    private static HashSet<string> ResolveDeclared(
        WorkloadManifest workload,
        IReadOnlyDictionary<string, string?> operatorValues,
        Dictionary<string, string?> resolved)
    {
        var declaredNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var p in workload.Parameters)
        {
            if (string.IsNullOrEmpty(p.Name))
                continue;
            declaredNames.Add(p.Name);
            var offeredOnly = p.Required && WorkloadReservedParameters.OperatorRequirable.Contains(p.Name);
            resolved[p.Name] = ResolveOne(p.Name, offeredOnly ? null : p.Default, operatorValues);
        }

        return declaredNames;
    }

    private static void ResolveReserved(
        WorkloadManifest workload,
        WorkloadProviderDescriptor provider,
        IReadOnlyDictionary<string, string?> operatorValues,
        HashSet<string> declaredNames,
        Dictionary<string, string?> resolved)
    {
        foreach (var (name, _) in WorkloadReservedParameters.For(workload))
        {
            if (declaredNames.Contains(name))
                continue;
            if (!WorkloadReservedParameters.AppliesOn(name, provider) && !operatorValues.ContainsKey(name))
                continue;
            resolved[name] = ResolveOne(name, WorkloadReservedParameters.SynthesizedDefault(workload, name), operatorValues);
        }
    }

    private static void ResolveDeviceIndexed(
        WorkloadManifest workload,
        WorkloadPrivileges priv,
        IReadOnlyDictionary<string, string?> operatorValues,
        Dictionary<string, string?> resolved)
    {
        foreach (var device in priv.Devices)
        {
            if (string.IsNullOrEmpty(device.Parameter) || device.MaxCount <= 1)
                continue;

            var declaredDefault = workload.Parameters
                .FirstOrDefault(p => string.Equals(p.Name, device.Parameter, StringComparison.Ordinal))?.Default;

            for (var i = 0; i < device.MaxCount; i++)
            {
                var key = DeviceIndexKey(device.Parameter, i);
                resolved[key] = ResolveOne(key, i == 0 ? declaredDefault : null, operatorValues);
            }
        }
    }

    private static void ResolveDeviceGroupIds(
        WorkloadPrivileges gidPriv,
        IReadOnlyDictionary<string, string?> operatorValues,
        Dictionary<string, string?> resolved)
    {
        foreach (var device in gidPriv.Devices)
        {
            if (string.IsNullOrEmpty(device.Parameter) || device.Group != WorkloadDeviceGroup.Auto)
                continue;

            IEnumerable<string> keys = device.MaxCount > 1
                ? Enumerable.Range(0, device.MaxCount).Select(i => DeviceIndexKey(device.Parameter, i))
                : new[] { device.Parameter };

            foreach (var key in keys)
            {
                var gidKey = DeviceGroupIdKey(key);
                resolved[gidKey] = ResolveOne(gidKey, defaultValue: null, operatorValues);
            }
        }
    }

    /// <summary>The synthesized resolution key for index <paramref name="index"/> of a multi-device slot.</summary>
    public static string DeviceIndexKey(string parameter, int index) => $"{parameter}[{index}]";

    /// <summary>The reserved key carrying a resolved device key's owning group id. Synthesized for every key a
    /// group:auto slot can bind; only a server-side writer fills it, since the accept-list refuses a submitted ':' name.</summary>
    public static string DeviceGroupIdKey(string deviceKey) => $"{deviceKey}:gid";

    /// <summary>The reserved node-placement name, always available like the resource overrides: which node runs a
    /// workload is the operator's call, not something an author grants. A declared NodeSelector param still works.</summary>
    public const string NodeSelectorParameterName = "nodeSelector";

    /// <summary>The reserved user-namespace switch, synthesized only where the provider supports it.</summary>
    public const string UserNamespaceParameterName = "security.userNamespace";

    /// <summary>True when the resolved map turns the user namespace on.</summary>
    public static bool IsUserNamespaceRequested(IReadOnlyDictionary<string, string?> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return resolved.TryGetValue(UserNamespaceParameterName, out var raw) && bool.TryParse(raw, out var on) && on;
    }

    /// <summary>The reserved node AppArmor profile name, synthesized only where the provider supports it.</summary>
    public const string AppArmorProfileParameterName = "security.appArmorProfile";

    /// <summary>The node AppArmor profile the resolved map names, or null for the runtime's default.</summary>
    public static string? AppArmorProfile(IReadOnlyDictionary<string, string?> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return resolved.TryGetValue(AppArmorProfileParameterName, out var raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw.Trim()
            : null;
    }

    /// <summary>The reserved switch that makes the container's root filesystem read-only. Only the operator sets it;
    /// a manifest may redeclare it to suggest a default.</summary>
    public const string ReadOnlyRootFilesystemParameterName = "security.readOnlyRootFilesystem";

    /// <summary>True when the resolved <see cref="ReadOnlyRootFilesystemParameterName"/> is <c>true</c>.</summary>
    public static bool IsReadOnlyRootFilesystem(IReadOnlyDictionary<string, string?> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return resolved.TryGetValue(ReadOnlyRootFilesystemParameterName, out var raw) && bool.TryParse(raw?.Trim(), out var on) && on;
    }

    /// <summary>The reserved user a container runs as. Only the operator sets it: a manifest may suggest a value and
    /// require one, and with neither the container runs as the user its image names.</summary>
    public const string RunAsUserParameterName = "security.runAsUser";

    /// <summary>The reserved primary group a container runs as, set by the operator like
    /// <see cref="RunAsUserParameterName"/>.</summary>
    public const string RunAsGroupParameterName = "security.runAsGroup";

    /// <summary>The reserved group that owns the workload's volumes and that its container joins, set by the operator.
    /// A manifest's <c>privileges.fsGroup</c> is its suggested value.</summary>
    public const string FsGroupParameterName = "security.fsGroup";

    /// <summary>The reserved replica count of a <c>service</c> workload, set by the operator or the host. Unset means
    /// one replica.</summary>
    public const string ReplicasParameterName = "workload.replicas";

    /// <summary>The most replicas a workload may ask for.</summary>
    public const int MaxReplicas = 20;

    /// <summary>The replica count the resolved map asks for: null when unset, zero when the value is not a whole number
    /// from 1 to <see cref="MaxReplicas"/>.</summary>
    public static int? RequestedReplicas(IReadOnlyDictionary<string, string?> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (!resolved.TryGetValue(ReplicasParameterName, out var raw) || string.IsNullOrWhiteSpace(raw))
            return null;
        return int.TryParse(raw.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
            && count is >= 1 and <= MaxReplicas
                ? count
                : 0;
    }

    /// <summary>The always-available operator resource-override reserved names.</summary>
    public static readonly IReadOnlyList<string> ResourceOverrideParameterNames =
    [
        "resources.requests.cpu", "resources.requests.memory",
        "resources.limits.cpu", "resources.limits.memory",
    ];

    private static string? ResolveOne(string name, string? defaultValue, IReadOnlyDictionary<string, string?> operatorValues)
    {
        if (operatorValues.TryGetValue(name, out var opValue) && !string.IsNullOrWhiteSpace(opValue))
            return opValue;
        return defaultValue;
    }

    private static void EnforcePathPolicies(WorkloadManifest workload, Dictionary<string, string?> resolved)
    {
        var priv = workload.Privileges;
        if (priv is null)
            return;

        EnforceDevicePaths(priv, resolved);
        EnforceHostPaths(priv, resolved);
        EnforceDbusPath(priv, resolved);
    }

    private static void EnforceDevicePaths(WorkloadPrivileges priv, Dictionary<string, string?> resolved)
    {
        foreach (var device in priv.Devices)
        {
            if (string.IsNullOrEmpty(device.Parameter))
                continue;

            var keys = new List<string> { device.Parameter };
            for (var i = 0; i < device.MaxCount; i++)
                keys.Add(DeviceIndexKey(device.Parameter, i));

            foreach (var key in keys)
            {
                if (resolved.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                    && !WorkloadHostPathPolicy.IsAllowedDevicePath(value.Trim()))
                {
                    throw new WorkloadParameterResolutionException(
                        key, $"device path '{value}' must be under /dev/** (a resolved value cannot widen the mount).");
                }
            }
        }
    }

    private static void EnforceHostPaths(WorkloadPrivileges priv, Dictionary<string, string?> resolved)
    {
        foreach (var hp in priv.HostPaths)
        {
            if (string.IsNullOrEmpty(hp.Parameter))
                continue;
            if (resolved.TryGetValue(hp.Parameter, out var hpValue) && !string.IsNullOrWhiteSpace(hpValue))
            {
                var allowed = WorkloadHostPathPolicy.IsAllowedHostInspectPath(hpValue.Trim());
                if (!allowed)
                    throw new WorkloadParameterResolutionException(
                        hp.Parameter,
                        $"host path '{hpValue}' must be under /sys/**, /proc/**, /run/**, /var/run/**, /dev/serial, or /dev/dri, {WorkloadHostPathRefusal.Display} (a resolved value cannot widen the mount).");
            }
        }
    }

    private static void EnforceDbusPath(WorkloadPrivileges priv, Dictionary<string, string?> resolved)
    {
        if (priv.HostDbus
            && resolved.TryGetValue(WorkloadPrivilegeRequirements.DbusHostPathParameter, out var dbus)
            && !string.IsNullOrWhiteSpace(dbus)
            && !WorkloadHostPathPolicy.IsAllowedDbusPath(dbus.Trim()))
        {
            throw new WorkloadParameterResolutionException(
                WorkloadPrivilegeRequirements.DbusHostPathParameter,
                $"dbus host path '{dbus}' must be under /run/** or /var/run/**, {WorkloadHostPathRefusal.Display} (a resolved value cannot widen the mount).");
        }
    }

    private static void EnforceNetworkAttachmentGrammar(
        WorkloadManifest workload,
        Dictionary<string, string?> resolved,
        WorkloadProviderDescriptor provider)
    {
        if (workload.Network is not { } net || !(net.HostNetwork || net.Attachments.Count > 0))
            return;

        resolved.TryGetValue(WorkloadNetworkAttachmentGrammar.NetworkModeParameter, out var rawMode);
        if (!string.IsNullOrWhiteSpace(rawMode) && WorkloadNetworkAttachmentGrammar.ParseMode(rawMode) is null)
        {
            throw new WorkloadParameterResolutionException(
                WorkloadNetworkAttachmentGrammar.NetworkModeParameter,
                $"network mode '{rawMode}' is not one of "
                + $"'{WorkloadNetworkAttachmentGrammar.ClusterMode}', "
                + $"'{WorkloadNetworkAttachmentGrammar.HostNetworkMode}', "
                + $"'{WorkloadNetworkAttachmentGrammar.OperatorNetworkMode}' "
                + "(the wire spellings are case-sensitive).");
        }

        var mode = WorkloadNetworkResolution.ResolveMode(net, resolved);

        if (mode != WorkloadNetworkMode.OperatorNetwork
            && WorkloadNetworkResolution.FilledSlotParameter(net, resolved) is { } filledSlot)
        {
            throw new WorkloadParameterResolutionException(
                filledSlot,
                $"a network attachment is set, but the network mode is "
                + $"'{WorkloadNetworkAttachmentGrammar.ToWire(mode)}', which would drop it. Clear this parameter, or set "
                + $"'{WorkloadNetworkAttachmentGrammar.NetworkModeParameter}' to "
                + $"'{WorkloadNetworkAttachmentGrammar.OperatorNetworkMode}' or leave it unset.");
        }

        resolved.TryGetValue(WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter, out var rawAttachments);

        var normalized = WorkloadNetworkAttachmentGrammar.NormalizeForMode(mode, rawAttachments, out _);
        resolved[WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter] = normalized;

        var strict = provider.RequiresRfc1123AttachmentNames;
        var attachments = mode == WorkloadNetworkMode.OperatorNetwork
            ? WorkloadNetworkResolution.FlattenAttachments(net, resolved)
            : [];
        var combined = string.Join(',', attachments);
        var normalizedIsValid = WorkloadNetworkAttachmentGrammar.IsValidValue(normalized, strict);
        if (!normalizedIsValid || !WorkloadNetworkAttachmentGrammar.IsValidValue(combined, strict))
        {
            throw new WorkloadParameterResolutionException(
                WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter,
                $"network attachment value '{(normalizedIsValid ? combined : normalized)}' must be a comma-separated list of at most "
                + $"{WorkloadNetworkAttachmentGrammar.MaxAttachments} distinct non-empty network names, each matching "
                + $"'{WorkloadNetworkAttachmentGrammar.NamePatternDisplay}'"
                + (strict
                    ? $" and, on {provider.Label}, additionally an RFC-1123 DNS subdomain "
                      + $"('{WorkloadNetworkAttachmentGrammar.Rfc1123SubdomainPatternDisplay}') naming a NetworkAttachmentDefinition."
                    : "."));
        }

        if (mode == WorkloadNetworkMode.OperatorNetwork && attachments.Count == 0)
        {
            throw new WorkloadParameterResolutionException(
                WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter,
                $"network mode '{WorkloadNetworkAttachmentGrammar.OperatorNetworkMode}' requires at least one "
                + "network attachment name, set through 'network.attachments' or an attachment parameter of the "
                + "manifest, but none resolved.");
        }
    }

    private static void EnforceUserNamespace(Dictionary<string, string?> resolved)
    {
        if (resolved.TryGetValue(UserNamespaceParameterName, out var raw)
            && !string.IsNullOrWhiteSpace(raw)
            && !bool.TryParse(raw, out _))
            throw new WorkloadParameterResolutionException(UserNamespaceParameterName, $"value '{raw}' is not 'true' or 'false'.");
    }

    private static void EnforceAppArmorProfile(Dictionary<string, string?> resolved)
    {
        if (AppArmorProfile(resolved) is not { } profile)
            return;
        if (profile.Length > MaxAppArmorProfileLength || !AppArmorProfileRegex().IsMatch(profile))
            throw new WorkloadParameterResolutionException(AppArmorProfileParameterName,
                $"'{profile}' is not an AppArmor profile name: letters, digits, '.', '_', '+' and '-', starting with a letter or digit, at most {MaxAppArmorProfileLength} characters.");
        if (string.Equals(profile, UnconfinedAppArmorProfile, StringComparison.Ordinal))
            throw new WorkloadParameterResolutionException(AppArmorProfileParameterName,
                "'unconfined' drops AppArmor confinement; leave the parameter empty for the runtime's default profile.");
    }

    private static void EnforceRunAs(Dictionary<string, string?> resolved, WorkloadProviderDescriptor provider)
    {
        foreach (var name in WorkloadRunAs.ParameterNames)
        {
            if (resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw) && WorkloadRunAs.ParseId(raw) is null)
                throw new WorkloadParameterResolutionException(name, $"'{raw}' is not a numeric ID from 0 to {int.MaxValue}.");
        }

        if (provider.SetsGroupOnlyWithUser
            && HasValue(resolved, RunAsGroupParameterName)
            && !HasValue(resolved, RunAsUserParameterName))
        {
            throw new WorkloadParameterResolutionException(RunAsGroupParameterName,
                $"{provider.Label} sets a container's group only together with its user; set {RunAsUserParameterName} as well.");
        }
    }

    private static void EnforceBoolean(Dictionary<string, string?> resolved, string name)
    {
        if (resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw) && !bool.TryParse(raw.Trim(), out _))
            throw new WorkloadParameterResolutionException(name, $"value '{raw}' is not 'true' or 'false'.");
    }

    private static void EnforceReplicas(Dictionary<string, string?> resolved)
    {
        if (RequestedReplicas(resolved) == 0)
            throw new WorkloadParameterResolutionException(ReplicasParameterName,
                $"value '{resolved[ReplicasParameterName]}' is not a whole number from 1 to {MaxReplicas}.");
    }

    private static bool HasValue(Dictionary<string, string?> resolved, string name)
        => resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw);

    private const int MaxAppArmorProfileLength = 253;

    private const string UnconfinedAppArmorProfile = "unconfined";

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex AppArmorProfileRegex();

    private static void EnforceHostPorts(WorkloadManifest workload, Dictionary<string, string?> resolved)
    {
        foreach (var port in workload.Network?.Ports ?? [])
        {
            if (string.IsNullOrEmpty(port.Name))
                continue;
            var name = WorkloadReservedParameters.HostPortParameter(port.Name);
            if (resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw)
                && !(int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var hostPort)
                     && hostPort is >= 1 and <= 65535))
            {
                throw new WorkloadParameterResolutionException(name, $"host port '{raw}' must be a whole number from 1 to 65535.");
            }
        }
    }

    private static void EnforceConfigMapNames(WorkloadManifest workload, Dictionary<string, string?> resolved)
    {
        foreach (var mount in workload.ConfigMapMounts)
        {
            if (string.IsNullOrEmpty(mount.Parameter))
                continue;
            if (resolved.TryGetValue(mount.Parameter, out var raw) && !string.IsNullOrWhiteSpace(raw)
                && !WorkloadNetworkAttachmentGrammar.IsRfc1123Subdomain(raw.Trim()))
            {
                throw new WorkloadParameterResolutionException(
                    mount.Parameter,
                    $"ConfigMap name '{raw}' must be a lowercase RFC 1123 DNS subdomain "
                    + $"('{WorkloadNetworkAttachmentGrammar.Rfc1123SubdomainPatternDisplay}', at most "
                    + $"{WorkloadNetworkAttachmentGrammar.MaxRfc1123SubdomainLength} characters).");
            }
        }
    }
}

/// <summary>Thrown when a resolved parameter value violates its path-prefix or network-value security
/// policy. Fail-closed: the desired spec is never materialized from a policy-violating resolution.</summary>
public class WorkloadParameterResolutionException : Exception
{
    public WorkloadParameterResolutionException(string parameterName, string message)
        : base($"Parameter '{parameterName}': {message}")
    {
        ParameterName = parameterName;
    }

    /// <summary>The offending parameter's name.</summary>
    public string ParameterName { get; }
}
