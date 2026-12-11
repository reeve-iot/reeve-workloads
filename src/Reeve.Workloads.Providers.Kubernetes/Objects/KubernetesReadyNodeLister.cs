using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Models;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesReadyNodeLister
{
    public static async Task<KubernetesReadyNodePartition> ListAsync(
        IKubernetes client,
        IReadOnlyDictionary<string, string> nodeEligibilitySelector,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        var nodes = await client.CoreV1.ListNodeAsync(cancellationToken: ct).ConfigureAwait(false);

        var matching = new List<string>();
        var excluded = new List<string>();
        foreach (var node in nodes?.Items ?? Enumerable.Empty<V1Node>())
        {
            if (!IsReadyForPinnedScan(node))
            {
                continue;
            }

            var name = node.Metadata?.Name;
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            (MatchesNodeEligibilitySelector(node, nodeEligibilitySelector) ? matching : excluded).Add(name);
        }

        return new KubernetesReadyNodePartition { Matching = matching, Excluded = excluded };
    }

    private static bool MatchesNodeEligibilitySelector(V1Node node, IReadOnlyDictionary<string, string>? selector)
    {
        if (selector is null || selector.Count == 0)
        {
            return true;
        }

        var labels = node.Metadata?.Labels;
        if (labels is null)
        {
            return false;
        }

        foreach (var required in selector)
        {
            if (!labels.TryGetValue(required.Key, out var value) ||
                !string.Equals(value, required.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReadyForPinnedScan(V1Node node)
    {
        if (node.Spec?.Unschedulable == true)
        {
            return false;
        }

        var taints = node.Spec?.Taints;
        if (taints is { Count: > 0 })
        {
            foreach (var taint in taints)
            {
                if (string.Equals(taint.Effect, "NoExecute", StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        var conditions = node.Status?.Conditions;
        if (conditions is null)
        {
            return false;
        }

        foreach (var condition in conditions)
        {
            if (string.Equals(condition.Type, "Ready", StringComparison.Ordinal))
            {
                return string.Equals(condition.Status, "True", StringComparison.Ordinal);
            }
        }

        return false;
    }
}
