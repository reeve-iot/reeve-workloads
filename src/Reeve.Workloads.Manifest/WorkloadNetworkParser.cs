using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestPatterns;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadNetworkParser
{
    private static readonly HashSet<string> NetworkKeys = new(StringComparer.Ordinal) { "hostNetwork", "mdns", "ipv6Required", "ports", "attachments" };
    private static readonly HashSet<string> PortKeys = new(StringComparer.Ordinal) { "name", "port", ProtocolKey, "external" };
    private static readonly HashSet<string> NetworkAttachmentSlotKeys = new(StringComparer.Ordinal) { ParameterKey, DescriptionKey };

    internal static WorkloadNetwork? Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.network";
        if (!TryGetObject(wl, "network", path, required: false, errs, out var net))
            return null;

        RejectUnknownKeys(net, path, NetworkKeys, errs);

        var ports = ParsePorts(net, path, errs);
        var attachments = ParseAttachments(net, path, errs);

        return new WorkloadNetwork
        {
            HostNetwork = ReadOptionalBoolChecked(net, "hostNetwork", $"{path}.hostNetwork", errs),
            Mdns = ReadOptionalBoolChecked(net, "mdns", $"{path}.mdns", errs),
            Ipv6Required = ReadOptionalBoolChecked(net, "ipv6Required", $"{path}.ipv6Required", errs),
            Ports = ports,
            Attachments = attachments,
        };
    }

    private static List<WorkloadPort> ParsePorts(JsonElement net, string path, List<DeploymentValidationError> errs)
    {
        var ports = new List<WorkloadPort>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (p, pPath) in ObjectItems(net, "ports", $"{path}.ports", "port", errs))
            ports.Add(ParsePort(p, pPath, path, seenNames, errs));
        return ports;
    }

    private static WorkloadPort ParsePort(
        JsonElement p, string pPath, string path, HashSet<string> seenNames, List<DeploymentValidationError> errs)
    {
        RejectUnknownKeys(p, pPath, PortKeys, errs);
        var name = ReadRequiredString(p, "name", $"{pPath}.name", errs) ?? string.Empty;
        var parsedPort = ReadRequiredInt(p, "port", $"{pPath}.port", errs);
        var port = parsedPort ?? 0;
        var protocol = ReadRequiredString(p, ProtocolKey, $"{pPath}.protocol", errs) ?? string.Empty;

        if (parsedPort is { } declaredPort && !IsValidPort(declaredPort))
            errs.Add(new($"{pPath}.port", $"Port {declaredPort} is out of range (1–65535).", DeploymentValidationCodes.InvalidPort));
        if (!string.IsNullOrEmpty(protocol) && !IsTcpOrUdp(protocol))
            errs.Add(new($"{pPath}.protocol", $"Port protocol '{protocol}' must be tcp or udp.", DeploymentValidationCodes.InvalidPortProtocol));
        if (!string.IsNullOrEmpty(name) && !seenNames.Add(name))
            errs.Add(new($"{path}.ports", $"Duplicate port name '{name}'.", DeploymentValidationCodes.DuplicatePortName));

        if (!string.IsNullOrEmpty(name) && !PortNamePattern.IsMatch(name))
            errs.Add(new($"{pPath}.name",
                $"Port name '{name}' must be an IANA_SVC_NAME: 1–15 characters of lowercase letters, digits and '-', at least one letter, no leading, trailing or consecutive '-'.",
                DeploymentValidationCodes.InvalidPortName));

        var external = ReadOptionalBoolChecked(p, "external", $"{pPath}.external", errs);

        return new WorkloadPort { Name = name, Port = port, Protocol = protocol, External = external };
    }

    private static List<WorkloadNetworkAttachmentSlot> ParseAttachments(JsonElement net, string path, List<DeploymentValidationError> errs)
    {
        var attachments = new List<WorkloadNetworkAttachmentSlot>();
        foreach (var (a, aPath) in ObjectItems(net, "attachments", $"{path}.attachments", "network attachment", errs))
        {
            RejectUnknownKeys(a, aPath, NetworkAttachmentSlotKeys, errs);
            var parameter = ReadRequiredString(a, ParameterKey, $"{aPath}.parameter", errs) ?? string.Empty;
            var description = ReadOptionalStringChecked(a, DescriptionKey, $"{aPath}.description", errs);

            attachments.Add(new WorkloadNetworkAttachmentSlot { Parameter = parameter, Description = description });
        }
        return attachments;
    }

    private static bool IsTcpOrUdp(string protocol) =>
        string.Equals(protocol, "tcp", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(protocol, "udp", StringComparison.OrdinalIgnoreCase);
}
