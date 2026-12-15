using System.Net;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Domain.DesiredSpec;

public static partial class WorkloadParameterResolver
{
    /// <summary>The reserved choice of how a workload's <c>external</c> ports are published: <c>none</c>, <c>host</c>,
    /// <c>nodePort</c> or <c>loadBalancer</c>. Synthesized only for a workload that declares an external port, and set
    /// only by the operator.</summary>
    public const string ExternalServiceParameterName = "network.externalService";

    /// <summary>The reserved address asked of the load balancer, with <c>network.externalService</c> <c>loadBalancer</c>.</summary>
    public const string LoadBalancerIpParameterName = "network.loadBalancerIP";

    /// <summary>The reserved external traffic policy (<c>Cluster</c> or <c>Local</c>) of the external Service.</summary>
    public const string ExternalTrafficPolicyParameterName = "network.externalTrafficPolicy";

    /// <summary>The reserved annotations of the external Service, written <c>key=value,key=value</c>.</summary>
    public const string ServiceAnnotationsParameterName = "network.serviceAnnotations";

    /// <summary>The external ports stay unpublished.</summary>
    public const string ExternalServiceNone = "none";

    /// <summary>Each external port is published on the host's interfaces at its own number.</summary>
    public const string ExternalServiceHost = "host";

    /// <summary>The external ports are published by a <c>NodePort</c> Service.</summary>
    public const string ExternalServiceNodePort = "nodePort";

    /// <summary>The external ports are published by a <c>LoadBalancer</c> Service.</summary>
    public const string ExternalServiceLoadBalancer = "loadBalancer";

    /// <summary>The values <see cref="ExternalServiceParameterName"/> accepts, as spelled.</summary>
    public static readonly IReadOnlyList<string> ExternalServiceValues =
        [ExternalServiceNone, ExternalServiceHost, ExternalServiceNodePort, ExternalServiceLoadBalancer];

    /// <summary>The values <see cref="ExternalTrafficPolicyParameterName"/> accepts, as Kubernetes spells them.</summary>
    public static readonly IReadOnlyList<string> ExternalTrafficPolicies = ["Cluster", "Local"];

    private const char AnnotationSeparator = ',';

    /// <summary>The resolved external-service choice, <see cref="ExternalServiceNone"/> when unset.</summary>
    public static string ExternalService(IReadOnlyDictionary<string, string?> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        return Trimmed(resolved, ExternalServiceParameterName) ?? ExternalServiceNone;
    }

    /// <summary>Parses a <see cref="ServiceAnnotationsParameterName"/> value into its annotations, ordered by key.
    /// Throws <see cref="WorkloadParameterResolutionException"/> for a value <see cref="DescribeInvalidAnnotations"/>
    /// refuses.</summary>
    public static IReadOnlyDictionary<string, string> ServiceAnnotations(string? raw)
    {
        if (DescribeInvalidAnnotations(raw) is { } reason)
            throw new WorkloadParameterResolutionException(ServiceAnnotationsParameterName, reason);
        var annotations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in AnnotationEntries(raw))
            annotations[key] = value;
        return annotations;
    }

    /// <summary>Why <paramref name="raw"/> is not a list of Service annotations, or null when it is.</summary>
    public static string? DescribeInvalidAnnotations(string? raw)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, value) in AnnotationEntries(raw))
        {
            if (WorkloadNodeSelectorGrammar.DescribeInvalidKey(key) is { } keyReason)
                return $"annotation key '{key}' is not valid: {keyReason}";
            if (value.Any(char.IsControl))
                return $"the value of annotation '{key}' holds a control character.";
            if (!seen.Add(key))
                return $"annotation '{key}' is given twice.";
        }

        return null;
    }

    /// <summary>Why <paramref name="name"/> is not the extended resource of a device plugin, or null when it is.</summary>
    public static string? DescribeInvalidDeviceResource(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var slash = name.IndexOf('/');
        if (slash < 0)
            return "a device plugin's resource is named with its domain, as in gpu.intel.com/i915; cpu, memory and hugepages are not devices.";
        if (WorkloadNodeSelectorGrammar.DescribeInvalidKey(name) is { } reason)
            return reason;
        if (name.StartsWith("requests.", StringComparison.Ordinal))
            return "a resource name may not start with 'requests.', which Kubernetes reserves for quotas.";
        if (WorkloadNodeSelectorGrammar.DescribeInvalidKey("requests." + name) is { } quotaReason)
            return $"its quota name 'requests.{name}' is not valid: {quotaReason}";
        var prefix = name[..slash];
        if (string.Equals(prefix, "kubernetes.io", StringComparison.Ordinal)
            || prefix.EndsWith(".kubernetes.io", StringComparison.Ordinal))
            return "names under kubernetes.io are Kubernetes' own resources, not a device plugin's.";
        return null;
    }

    private static string? DescribeInvalidLoadBalancerIp(string address)
    {
        if (address.Contains('%') || !IPAddress.TryParse(address, out var ip))
            return $"'{address}' is not an IP address.";
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && !string.Equals(ip.ToString(), address, StringComparison.Ordinal))
            return $"'{address}' is not written as four decimal numbers; write it as {ip}.";
        return null;
    }

    private static IEnumerable<(string Key, string Value)> AnnotationEntries(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            yield break;

        foreach (var entry in raw.Split(AnnotationSeparator))
        {
            var expr = entry.Trim();
            if (expr.Length == 0)
                continue;
            var eq = expr.IndexOf('=');
            yield return eq < 0 ? (expr, string.Empty) : (expr[..eq].Trim(), expr[(eq + 1)..].Trim());
        }
    }

    private static void EnforceExternalService(WorkloadManifest workload, Dictionary<string, string?> resolved)
    {
        var externalPorts = workload.Network?.Ports.Where(p => p.External && !string.IsNullOrEmpty(p.Name)).ToList() ?? [];
        if (externalPorts.Count == 0)
            return;

        var choice = ExternalService(resolved);
        if (!ExternalServiceValues.Contains(choice))
        {
            throw new WorkloadParameterResolutionException(ExternalServiceParameterName,
                $"'{choice}' is not one of {string.Join(", ", ExternalServiceValues.Select(v => $"'{v}'"))} (the spellings are case-sensitive).");
        }

        var publishedByService = choice is ExternalServiceNodePort or ExternalServiceLoadBalancer;

        if (choice == ExternalServiceLoadBalancer && Trimmed(resolved, LoadBalancerIpParameterName) is { } address
            && DescribeInvalidLoadBalancerIp(address) is { } reason)
        {
            throw new WorkloadParameterResolutionException(LoadBalancerIpParameterName, reason);
        }

        if (publishedByService && Trimmed(resolved, ExternalTrafficPolicyParameterName) is { } policy
            && !ExternalTrafficPolicies.Contains(policy))
        {
            throw new WorkloadParameterResolutionException(ExternalTrafficPolicyParameterName,
                $"'{policy}' is not 'Cluster' or 'Local' (the spellings are case-sensitive).");
        }

        if (publishedByService && Trimmed(resolved, ServiceAnnotationsParameterName) is { } annotations
            && DescribeInvalidAnnotations(annotations) is { } annotationReason)
        {
            throw new WorkloadParameterResolutionException(ServiceAnnotationsParameterName, annotationReason);
        }

        if (choice == ExternalServiceHost)
            RefuseExplicitHostPorts(externalPorts, resolved);
    }

    private static void RefuseExplicitHostPorts(List<WorkloadPort> externalPorts, Dictionary<string, string?> resolved)
    {
        foreach (var port in externalPorts)
        {
            var hostPortName = WorkloadReservedParameters.HostPortParameter(port.Name);
            if (Trimmed(resolved, hostPortName) is { } hostPort)
            {
                throw new WorkloadParameterResolutionException(hostPortName,
                    $"port '{port.Name}' is published on host port {hostPort}, and {ExternalServiceParameterName} '{ExternalServiceHost}' publishes it on {port.Port}; clear one of the two.");
            }
        }
    }

    private static void EnforceDeviceResources(WorkloadManifest workload, Dictionary<string, string?> resolved)
    {
        foreach (var slot in workload.Privileges?.DeviceResources ?? [])
        {
            if (string.IsNullOrEmpty(slot.Parameter) || Trimmed(resolved, slot.Parameter) is not { } name)
                continue;
            if (DescribeInvalidDeviceResource(name) is { } reason)
                throw new WorkloadParameterResolutionException(slot.Parameter, $"'{name}' is not a device plugin's resource: {reason}");
        }
    }

    private static string? Trimmed(IReadOnlyDictionary<string, string?> resolved, string name)
        => resolved.TryGetValue(name, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : null;
}
