using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Providers.Kubernetes;

internal sealed class KubernetesLogReader : IKubernetesLogReader
{
    private readonly IKubernetesPodLogSource _source;

    public KubernetesLogReader(IKubernetesPodLogSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public async Task<WorkloadLogs> ReadAsync(
        IKubernetes client,
        string @namespace,
        WorkloadRef reference,
        int tailLines,
        bool previousContainer,
        string? replica,
        CancellationToken ct)
    {
        try
        {
            var pods = await _source
                .ListPodsAsync(client, @namespace, reference.InstanceSelectorLabels, ct)
                .ConfigureAwait(false);

            if (pods is null || pods.Count == 0)
            {
                return WorkloadLogs.Empty();
            }

            var target = replica is null
                ? pods[0]
                : pods.FirstOrDefault(pod => string.Equals(pod.PodName, replica, StringComparison.Ordinal));

            if (target is null)
            {
                return WorkloadLogs.Empty();
            }

            var includePrevious = previousContainer || target.RestartCount > 0;

            var currentLog = await _source
                .ReadPodLogAsync(client, @namespace, target.PodName, tailLines, previous: false, ct)
                .ConfigureAwait(false);

            if (currentLog is null)
            {
                return WorkloadLogs.Empty();
            }

            string? previousLog = null;
            if (includePrevious)
            {
                previousLog = await _source
                    .ReadPodLogAsync(client, @namespace, target.PodName, tailLines, previous: true, ct)
                    .ConfigureAwait(false);
            }

            return Assemble(currentLog, previousLog, target.RestartCount, previousContainer, tailLines)
                with { Replica = target.PodName };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return WorkloadLogs.Empty();
        }
    }

    internal static WorkloadLogs Assemble(
        string? currentLog,
        string? previousLog,
        int restartCount,
        bool previousRequested,
        int tailLines)
    {
        var previous = ParseLines(previousLog);
        var current = ParseLines(currentLog);
        List<WorkloadLogLine> marker = [];

        if (restartCount > 0 || (previousRequested && previousLog is not null))
        {
            marker.Add(WorkloadLogLine.RestartMarker(
                string.Format(
                    CultureInfo.InvariantCulture,
                    "--- previous container instance (restarts: {0}) ---",
                    restartCount)));
        }

        if (previousRequested)
        {
            var previousDropped = DropOldest(previous, tailLines);
            var currentDropped = DropOldest(current, tailLines);
            return new WorkloadLogs
            {
                Lines = [.. previous, .. marker, .. current],
                Truncated = previousDropped || currentDropped,
            };
        }

        List<WorkloadLogLine> combined = [.. previous, .. marker, .. current];
        var dropped = DropOldest(combined, tailLines);
        return new WorkloadLogs { Lines = combined, Truncated = dropped };
    }

    private static List<WorkloadLogLine> ParseLines(string? raw) =>
        SplitLines(raw).Select(WorkloadLogTail.ParseTimestampedLine).ToList();

    private static bool DropOldest(List<WorkloadLogLine> lines, int tailLines)
    {
        if (tailLines <= 0 || lines.Count <= tailLines)
        {
            return false;
        }

        lines.RemoveRange(0, lines.Count - tailLines);
        return true;
    }

    private static string[] SplitLines(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);

        if (normalized.EndsWith('\n'))
        {
            normalized = normalized[..^1];
        }

        return normalized.Split('\n');
    }
}
