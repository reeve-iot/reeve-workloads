using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Providers.Kubernetes;

internal sealed record KubernetesWorkloadCondition
{
    public const string AttachmentMissingId = "attachment-missing";

    public required string Id { get; init; }

    public required string NetworkName { get; init; }

    public string Message => string.Format(
        CultureInfo.InvariantCulture,
        "{0} [{1}]: the pod could not be given a network sandbox — the attachment \"{1}\" could not be attached "
        + "(its NetworkAttachmentDefinition is missing or was renamed, or its CNI plugin is unavailable). Reeve does "
        + "not own this network's lifecycle — re-create the attachment, or update the workload to reference the new name.",
        Id,
        NetworkName);

    public static KubernetesWorkloadCondition AttachmentMissing(string networkName) => new()
    {
        Id = AttachmentMissingId,
        NetworkName = networkName,
    };
}

internal static partial class KubernetesStatusMapper
{
    public const int RecentEventCap = 20;

    public static WorkloadStatus Map(KubernetesWorkloadRaw? raw)
    {
        var status = MapPhase(raw);
        return raw is { MissingClaims.Count: > 0 } ? status with { MissingVolumes = raw.MissingClaims } : status;
    }

    private static WorkloadStatus MapPhase(KubernetesWorkloadRaw? raw)
    {
        if (raw is null)
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Unknown,
                ProviderReady = false,
                Message = "Kubernetes API server unreachable — workload status is unknown.",
            };
        }

        if (raw.Jobs.Count > 0)
        {
            return MapScanRun(raw);
        }

        return raw.Found
            ? MapFoundWorkload(raw)
            : WorkloadStatus.NotFound("No Kubernetes workload object matches the instance label selector.");
    }

    private static WorkloadStatus MapScanRun(KubernetesWorkloadRaw raw)
    {
        var scanEvents = MapEvents(raw.Events);
        var activeNodes = raw.Jobs.Count(j => j.Active >= 1);
        if (activeNodes >= 1)
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Running,
                ProviderReady = false,
                Message = string.Format(CultureInfo.InvariantCulture, "Scanning — {0} node(s) in progress.", activeNodes),
                ObservedImage = raw.ObservedImage,
                RecentEvents = scanEvents,
            };
        }

        var completedNodes = raw.Jobs.Count(j => j.Succeeded >= 1);
        var failedNodeNames = raw.Jobs
            .Where(j => j.Failed >= 1 && j.Succeeded == 0)
            .Select(j => string.IsNullOrWhiteSpace(j.NodeName) ? j.Name : j.NodeName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var scanRunTerminal = raw.Jobs.All(j => j.Succeeded >= 1 || j.Failed >= 1);
        var heldNodes = raw.Jobs.Count(j => j.Suspended && j.Succeeded == 0 && j.Failed == 0);
        return new WorkloadStatus
        {
            Phase = WorkloadProviderPhase.Ready,
            ProviderReady = true,
            ScanRunTerminal = scanRunTerminal,
            ScanFailedNodeNames = failedNodeNames,
            Message = ScanArmedMessage(heldNodes, completedNodes, failedNodeNames.Count),
            ObservedImage = raw.ObservedImage,
            RecentEvents = scanEvents,
        };
    }

    private static string ScanArmedMessage(int heldNodes, int completedNodes, int failedNodes)
    {
        if (heldNodes > 0)
        {
            return string.Format(CultureInfo.InvariantCulture, "Scan suspended — {0} node(s) held.", heldNodes);
        }

        return completedNodes > 0 || failedNodes > 0
            ? string.Format(CultureInfo.InvariantCulture, "Scan armed — last run: {0} node(s) completed, {1} failed.", completedNodes, failedNodes)
            : "Scan armed — ready to scan.";
    }

    private static WorkloadStatus MapFoundWorkload(KubernetesWorkloadRaw raw)
    {
        var events = MapEvents(raw.Events);
        var desired = raw.DesiredReplicas;
        var ready = raw.ReadyReplicas;

        if (raw.AnyPodFailed && !PartlyServes(raw))
        {
            return MapFailedPod(raw, events);
        }

        var meetsDesired = raw.RolloutCurrent && desired is { } d && d >= 1 && ready is { } r && r >= d;
        if (meetsDesired && raw.AllPodsRunning)
        {
            return ReadyStatus(raw, events, ready, desired);
        }

        if (PartlyServes(raw))
        {
            return PartlyReadyStatus(raw, events);
        }

        if (TryDetectAttachmentMissing(raw.BlockedPodEvents) is { } attachmentMissing)
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Failed,
                ProviderReady = false,
                RestartCount = raw.PodRestartCount,
                Message = attachmentMissing.Message,
                ObservedImage = raw.ObservedImage,
                RecentEvents = events,
            };
        }

        if (raw.HasPods)
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Running,
                ProviderReady = false,
                RestartCount = raw.PodRestartCount,
                Message = WithBlockReason(Progress(raw), raw.PodBlockReason),
                ObservedImage = raw.ObservedImage,
                RecentEvents = events,
            };
        }

        if (!raw.PodsRead)
        {
            return meetsDesired
                ? ReadyStatus(raw, events, ready, desired)
                : PodsUnreadStatus(raw, events);
        }

        if (raw.CreationRefusal.Message is { } refusal)
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Failed,
                ProviderReady = false,
                Message = "Kubernetes refused to create the pod: " + refusal,
                FailureIsRetried = true,
                ObservedImage = raw.ObservedImage,
                RecentEvents = events,
            };
        }

        return new WorkloadStatus
        {
            Phase = WorkloadProviderPhase.Pending,
            ProviderReady = false,
            RestartCount = raw.PodRestartCount,
            Message = NoPodsMessage(desired, raw.CreationRefusal.Forbidden),
            ObservedImage = raw.ObservedImage,
            RecentEvents = events,
        };
    }

    private static string NoPodsMessage(int? desired, bool refusalForbidden)
    {
        if (desired is 0)
        {
            return "Scaled to 0 — no pods scheduled.";
        }

        return refusalForbidden
            ? "No pods scheduled yet. Kubernetes could not create the pod; to show why, grant list on replicasets in apps."
            : "No pods scheduled yet.";
    }

    private static bool PartlyServes(KubernetesWorkloadRaw raw)
        => raw is { Kind: "Deployment", RolloutCurrent: true, DesiredReplicas: > 1 and var desired, ReadyReplicas: >= 1 and var ready }
           && ready < desired;

    private static string Progress(KubernetesWorkloadRaw raw)
        => raw.RolloutCurrent
            ? string.Format(CultureInfo.InvariantCulture, "{0}/{1} ready.", raw.ReadyReplicas ?? 0, raw.DesiredReplicas ?? 0)
            : string.Format(
                CultureInfo.InvariantCulture,
                "Rolling out the current revision: {0}/{1} updated, {2}/{1} ready.",
                raw.UpdatedReplicas ?? 0, raw.DesiredReplicas ?? 0, raw.ReadyReplicas ?? 0);

    private static WorkloadStatus MapFailedPod(KubernetesWorkloadRaw raw, List<WorkloadProviderEvent> events)
        => new()
        {
            Phase = WorkloadProviderPhase.Failed,
            ProviderReady = false,
            RestartCount = raw.PodRestartCount,
            Message = WithBlockReason(
                raw.PodRestartCount > 0
                    ? string.Format(CultureInfo.InvariantCulture, "Pod failing (restarts: {0}).", raw.PodRestartCount)
                    : "Pod failing.",
                raw.PodBlockReason),
            ObservedImage = raw.ObservedImage,
            RecentEvents = events,
        };

    private static WorkloadStatus ReadyStatus(
        KubernetesWorkloadRaw raw, List<WorkloadProviderEvent> events, int? ready, int? desired)
        => new()
        {
            Phase = WorkloadProviderPhase.Ready,
            ProviderReady = true,
            ReadyReplicas = desired > 1 ? ready : null,
            DesiredReplicas = desired > 1 ? desired : null,
            RestartCount = raw.PodRestartCount,
            Message = string.Format(CultureInfo.InvariantCulture, "{0}/{1} ready.", ready, desired),
            ObservedImage = raw.ObservedImage,
            RecentEvents = events,
        };

    private static WorkloadStatus PartlyReadyStatus(KubernetesWorkloadRaw raw, List<WorkloadProviderEvent> events)
        => new()
        {
            Phase = WorkloadProviderPhase.Ready,
            ProviderReady = true,
            ReadyReplicas = raw.ReadyReplicas,
            DesiredReplicas = raw.DesiredReplicas,
            RestartCount = raw.PodRestartCount,
            Message = WithBlockReason(
                string.Format(CultureInfo.InvariantCulture, "{0} of {1} replicas ready.", raw.ReadyReplicas, raw.DesiredReplicas),
                raw.PodBlockReason),
            ObservedImage = raw.ObservedImage,
            RecentEvents = events,
        };

    private static WorkloadStatus PodsUnreadStatus(KubernetesWorkloadRaw raw, List<WorkloadProviderEvent> events)
        => new()
        {
            Phase = WorkloadProviderPhase.Unknown,
            ProviderReady = false,
            RestartCount = raw.PodRestartCount,
            Message = "Workload object read, but pod status could not be read this pass — status is unknown.",
            ObservedImage = raw.ObservedImage,
            RecentEvents = events,
        };

    private static string WithBlockReason(string summary, string? blockReason)
        => blockReason is null ? summary : summary + " Pod not ready: " + blockReason;

    public static KubernetesWorkloadCondition? TryReadAttachmentMissing(string? message)
    {
        const string prefix = KubernetesWorkloadCondition.AttachmentMissingId + " [";
        if (message is null || !message.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var close = message.IndexOf("]:", prefix.Length, StringComparison.Ordinal);
        if (close <= prefix.Length)
        {
            return null;
        }

        return KubernetesWorkloadCondition.AttachmentMissing(message[prefix.Length..close]);
    }

    public static KubernetesWorkloadCondition? TryReadAttachmentMissing(WorkloadStatus? status)
        => TryReadAttachmentMissing(status?.Message);

    private const string SandboxCreationFailedReason = "FailedCreatePodSandBox";

    [GeneratedRegex("error adding container to network\\s+\"(?<n>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CniAddFailurePattern();

    [GeneratedRegex("network[-_ ]?attachment[-_ ]?definitions?(?:\\.k8s\\.cni\\.cncf\\.io)?\\s+(?:\"(?<n>[^\"]+)\"|(?<n>[A-Za-z0-9][A-Za-z0-9._/-]*))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex AttachmentDefinitionPattern();

    [GeneratedRegex("network\\s+\"(?<n>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamedNetworkPattern();

    private static readonly Regex[] AttachmentNamePatterns =
    [
        CniAddFailurePattern(),
        AttachmentDefinitionPattern(),
        NamedNetworkPattern(),
    ];

    private static KubernetesWorkloadCondition? TryDetectAttachmentMissing(
        IReadOnlyList<(DateTimeOffset AtUtc, string Reason, string Message, bool Warning)> events)
    {
        if (events.Count == 0)
        {
            return null;
        }

        foreach (var e in events.OrderByDescending(e => e.AtUtc))
        {
            if (!string.Equals(e.Reason, SandboxCreationFailedReason, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryExtractNetworkName(e.Message) is { } networkName)
            {
                return KubernetesWorkloadCondition.AttachmentMissing(networkName);
            }
        }

        return null;
    }

    private static string? TryExtractNetworkName(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        foreach (var pattern in AttachmentNamePatterns)
        {
            var match = pattern.Match(message);
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups["n"].Value.Trim().Trim('"', '\'', '.', ',', ';', ':');
            if (name.Length > 0)
            {
                return name;
            }
        }

        return null;
    }

    private static List<WorkloadProviderEvent> MapEvents(
        IReadOnlyList<(DateTimeOffset AtUtc, string Reason, string Message, bool Warning)> events)
    {
        if (events.Count == 0)
        {
            return [];
        }

        return events
            .OrderBy(e => e.AtUtc)
            .Select(e => new WorkloadProviderEvent
            {
                AtUtc = e.AtUtc,
                Reason = e.Reason,
                Message = e.Message,
                Severity = e.Warning ? WorkloadEventSeverity.Warning : WorkloadEventSeverity.Normal,
            })
            .TakeLast(RecentEventCap)
            .ToList();
    }
}
