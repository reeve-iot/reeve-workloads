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

        return net?.HostNetwork == true ? WorkloadNetworkMode.HostNetwork : WorkloadNetworkMode.Cluster;
    }

    internal static List<string> FlattenAttachments(
        WorkloadNetwork net, IReadOnlyDictionary<string, string?> resolved)
        => AttachmentNames(
            net.Attachments
                .Select(slot => slot.Parameter)
                .Prepend(WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter),
            resolved);

    internal static List<string> AppliedAttachments(
        WorkloadNetwork? net, IReadOnlyDictionary<string, string?> resolved)
        => net is not null && ResolveMode(net, resolved) == WorkloadNetworkMode.OperatorNetwork
            ? FlattenAttachments(net, resolved)
            : [];

    internal static List<string> FilledSlotParameters(
        WorkloadNetwork net, IReadOnlyDictionary<string, string?> resolved)
        => net.Attachments
            .Select(slot => slot.Parameter)
            .Where(parameter => AttachmentNames([parameter], resolved).Count > 0)
            .ToList();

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
