using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Domain.Network;

internal static class WorkloadNetworkResolution
{
    internal static WorkloadNetworkMode ResolveMode(
        WorkloadNetwork? net, IReadOnlyDictionary<string, string?> resolved)
    {
        if (resolved.TryGetValue(WorkloadNetworkAttachmentGrammar.NetworkModeParameter, out var raw)
            && WorkloadNetworkAttachmentGrammar.ParseMode(raw?.Trim()) is { } explicitMode)
        {
            return explicitMode;
        }

        if (net is null)
            return WorkloadNetworkMode.Cluster;

        if (net.HostNetwork)
            return WorkloadNetworkMode.HostNetwork;

        return SlotNames(net, resolved).Any()
            ? WorkloadNetworkMode.OperatorNetwork
            : WorkloadNetworkMode.Cluster;
    }

    internal static IReadOnlyList<string> SlotNames(
        WorkloadNetwork net, IReadOnlyDictionary<string, string?> resolved)
        => AttachmentNames(net.Attachments.Select(slot => slot.Parameter), resolved);

    internal static List<string> FlattenAttachments(
        WorkloadNetwork net, IReadOnlyDictionary<string, string?> resolved)
        => AttachmentNames(
            net.Attachments
                .Select(slot => slot.Parameter)
                .Prepend(WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter),
            resolved);

    internal static string? FilledSlotParameter(
        WorkloadNetwork net, IReadOnlyDictionary<string, string?> resolved)
        => net.Attachments
            .Select(slot => slot.Parameter)
            .FirstOrDefault(parameter => AttachmentNames([parameter], resolved).Count > 0);

    private static List<string> AttachmentNames(
        IEnumerable<string> parameterNames, IReadOnlyDictionary<string, string?> resolved)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameterName in parameterNames)
        {
            if (string.IsNullOrEmpty(parameterName)
                || !resolved.TryGetValue(parameterName, out var raw)
                || string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            foreach (var piece in raw.Split(','))
            {
                var name = piece.Trim();
                if (name.Length > 0 && seen.Add(name))
                    ordered.Add(name);
            }
        }

        return ordered;
    }
}
