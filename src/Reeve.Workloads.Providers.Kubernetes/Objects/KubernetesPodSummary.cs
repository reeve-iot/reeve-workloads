using System;
using System.Collections.Generic;
using k8s.Models;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesPodSummary
{
    private KubernetesPodSummary(bool allRunning)
    {
        AllRunning = allRunning;
    }

    public int RestartCount { get; private set; }

    public string? ObservedImage { get; private set; }

    public bool AllRunning { get; private set; }

    public bool AnyFailed { get; private set; }

    public static KubernetesPodSummary Of(IList<V1Pod> pods)
    {
        var summary = new KubernetesPodSummary(allRunning: pods.Count > 0);
        foreach (var pod in pods)
        {
            summary.Add(pod);
        }

        return summary;
    }

    private void Add(V1Pod pod)
    {
        var phase = pod.Status?.Phase;
        if (!string.Equals(phase, "Running", StringComparison.Ordinal))
        {
            AllRunning = false;
        }

        if (string.Equals(phase, "Failed", StringComparison.Ordinal))
        {
            AnyFailed = true;
        }

        foreach (var container in pod.Status?.ContainerStatuses ?? new List<V1ContainerStatus>())
        {
            Add(container);
        }
    }

    private void Add(V1ContainerStatus container)
    {
        if (container.RestartCount > RestartCount)
        {
            RestartCount = container.RestartCount;
        }

        ObservedImage ??= container.Image;

        if (IsFailing(container.State))
        {
            AnyFailed = true;
        }
    }

    private static bool IsFailing(V1ContainerState? state)
    {
        var waitingReason = state?.Waiting?.Reason;
        return string.Equals(waitingReason, "CrashLoopBackOff", StringComparison.Ordinal)
            || string.Equals(waitingReason, "ImagePullBackOff", StringComparison.Ordinal)
            || string.Equals(waitingReason, "ErrImagePull", StringComparison.Ordinal)
            || (state?.Terminated is { } term && term.ExitCode != 0);
    }
}
