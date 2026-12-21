using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Docker.DotNet;
using Docker.DotNet.Models;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Providers.Docker;

internal sealed class DockerStatusMapper : IDockerStatusMapper
{
    private readonly TimeProvider _time;

    public DockerStatusMapper(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    public async Task<WorkloadStatus> GetStatusAsync(
        IDockerClient client,
        WorkloadRef reference,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        IList<ContainerListResponse>? listed;
        try
        {
            listed = await client.Containers
                .ListContainersAsync(
                    new ContainersListParameters
                    {
                        All = true,
                        Filters = InstanceLabelFilter(reference.InstanceId),
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Unknown();
        }

        return await ResolveAsync(client, listed, reference.InstanceId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<WorkloadRef, WorkloadStatus>> GetStatusesAsync(
        IDockerClient client,
        IReadOnlyList<WorkloadRef> references,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(references);

        IList<ContainerListResponse>? listed;
        try
        {
            listed = await client.Containers
                .ListContainersAsync(
                    new ContainersListParameters { All = true, Filters = AnyInstanceLabelFilter() },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            var unreachable = new Dictionary<WorkloadRef, WorkloadStatus>(references.Count);
            foreach (var reference in references)
            {
                unreachable[reference] = Unknown();
            }

            return unreachable;
        }

        var statuses = new Dictionary<WorkloadRef, WorkloadStatus>(references.Count);
        foreach (var reference in references)
        {
            statuses[reference] = await ResolveAsync(client, listed, reference.InstanceId, cancellationToken).ConfigureAwait(false);
        }

        return statuses;
    }

    private async Task<WorkloadStatus> ResolveAsync(
        IDockerClient client,
        IList<ContainerListResponse>? listed,
        Guid instanceId,
        CancellationToken cancellationToken)
    {
        try
        {
            var mine = (listed ?? new List<ContainerListResponse>())
                .Where(c => HasInstanceLabel(c, instanceId))
                .OrderByDescending(c => c.Created)
                .ToList();

            if (mine.Count == 0)
            {
                return WorkloadStatus.NotFound("No docker container matches the instance label selector.");
            }

            var chosen = mine.FirstOrDefault(IsRunningListState) ?? mine[0];
            var observedImage = string.IsNullOrWhiteSpace(chosen.Image) ? null : chosen.Image;

            ContainerInspectResponse inspected;
            try
            {
                inspected = await client.Containers
                    .InspectContainerAsync(chosen.ID, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return WorkloadStatus.NotFound("The docker container was removed between the list and the status read.");
            }

            if (inspected.Config?.Labels?.ContainsKey(DockerProviderConstants.ScanRunLabelKey) != true)
            {
                return Map(inspected, observedImage);
            }

            if (IsOverdue(inspected))
            {
                await KillIfStillThereAsync(client, chosen.ID, cancellationToken).ConfigureAwait(false);
                try
                {
                    inspected = await client.Containers.InspectContainerAsync(chosen.ID, cancellationToken).ConfigureAwait(false);
                }
                catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    return WorkloadStatus.NotFound("The docker container was removed while its overdue run was being stopped.");
                }
            }

            return MapScanRun(inspected, observedImage);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Unknown();
        }
    }

    public async Task<bool> KillOverdueScanAsync(IDockerClient client, string containerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerId);

        ContainerInspectResponse inspected;
        try
        {
            inspected = await client.Containers.InspectContainerAsync(containerId, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        return IsOverdue(inspected) && await KillIfStillThereAsync(client, containerId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> KillIfStillThereAsync(IDockerClient client, string containerId, CancellationToken cancellationToken)
    {
        try
        {
            await client.Containers.KillContainerAsync(containerId, new ContainerKillParameters(), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DockerApiException ex) when (ex.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private bool IsOverdue(ContainerInspectResponse inspected)
        => inspected.State is { Running: true } state
            && DateTimeOffset.TryParse(
                state.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var startedAt)
            && _time.GetUtcNow() - startedAt > DockerProviderConstants.ScanRunDeadline;

    internal static WorkloadStatus Map(ContainerInspectResponse inspected, string? observedImage)
    {
        ArgumentNullException.ThrowIfNull(inspected);

        var state = inspected.State;
        var restartCount = ClampRestartCount(inspected.RestartCount);
        var status = state?.Status;

        var restarting = state is { Restarting: true }
            || string.Equals(status, "restarting", StringComparison.OrdinalIgnoreCase);

        if (state is { Running: true } && !restarting)
        {
            var health = state.Health?.Status;
            if (IsHealthNotReady(health))
            {
                return new WorkloadStatus
                {
                    Phase = WorkloadProviderPhase.Running,
                    ProviderReady = false,
                    RestartCount = restartCount,
                    Message = string.Format(CultureInfo.InvariantCulture, "Container running; healthcheck {0}.", health),
                    ObservedImage = observedImage,
                };
            }

            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Ready,
                ProviderReady = true,
                RestartCount = restartCount,
                Message = HasHealthcheck(health) ? "Container running and healthy." : "Container running.",
                ObservedImage = observedImage,
            };
        }

        if (string.Equals(status, "created", StringComparison.OrdinalIgnoreCase))
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Pending,
                ProviderReady = false,
                RestartCount = restartCount,
                Message = "Container created but not started yet.",
                ObservedImage = observedImage,
            };
        }

        if (state is { Paused: true } || string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Running,
                ProviderReady = false,
                RestartCount = restartCount,
                Message = "Container paused.",
                ObservedImage = observedImage,
            };
        }

        return new WorkloadStatus
        {
            Phase = WorkloadProviderPhase.Failed,
            ProviderReady = false,
            RestartCount = restartCount,
            Message = BuildFailedMessage(state, restartCount),
            ObservedImage = observedImage,
        };
    }

    internal static WorkloadStatus MapScanRun(ContainerInspectResponse inspected, string? observedImage)
    {
        ArgumentNullException.ThrowIfNull(inspected);

        var state = inspected.State;
        if (state is { Running: true } or { Status: "created" })
        {
            return new WorkloadStatus
            {
                Phase = WorkloadProviderPhase.Running,
                ProviderReady = false,
                Message = "Scanning — 1 node(s) in progress.",
                ObservedImage = observedImage,
            };
        }

        var failed = (state?.ExitCode ?? 0) != 0 || state is { Dead: true } or { Status: "dead" };
        var nodeName = inspected.Config?.Labels is { } labels && labels.TryGetValue(DockerProviderConstants.ScanNodeLabelKey, out var node)
            ? node
            : inspected.Name?.TrimStart('/') ?? string.Empty;
        return new WorkloadStatus
        {
            Phase = WorkloadProviderPhase.Ready,
            ProviderReady = true,
            ScanRunTerminal = true,
            ScanFailedNodeNames = failed ? [nodeName] : [],
            Message = failed
                ? "Scan armed — last run: 0 node(s) completed, 1 failed."
                : "Scan armed — last run: 1 node(s) completed, 0 failed.",
            ObservedImage = observedImage,
        };
    }

    private static WorkloadStatus Unknown() => new()
    {
        Phase = WorkloadProviderPhase.Unknown,
        ProviderReady = false,
        Message = "Docker daemon unreachable — workload status is unknown.",
    };

    private static bool IsHealthNotReady(string? health) =>
        string.Equals(health, "starting", StringComparison.OrdinalIgnoreCase)
        || string.Equals(health, "unhealthy", StringComparison.OrdinalIgnoreCase);

    private static bool HasHealthcheck(string? health) =>
        !string.IsNullOrEmpty(health) && !string.Equals(health, "none", StringComparison.OrdinalIgnoreCase);

    private static string BuildFailedMessage(State? state, int restartCount)
    {
        var statusText = string.IsNullOrEmpty(state?.Status) ? "stopped" : state.Status;
        var message = string.Format(CultureInfo.InvariantCulture, "Container {0} (exit code {1})", statusText, state?.ExitCode ?? 0);

        if (restartCount > 0)
        {
            message = string.Format(CultureInfo.InvariantCulture, "{0}, restarts: {1}", message, restartCount);
        }

        return message + ".";
    }

    private static int ClampRestartCount(long value) =>
        value <= 0 ? 0 : value >= int.MaxValue ? int.MaxValue : (int)value;

    private static Dictionary<string, IDictionary<string, bool>> InstanceLabelFilter(Guid instanceId) =>
        new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
        {
            ["label"] = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [$"{DockerProviderConstants.InstanceLabelKey}={instanceId:D}"] = true,
            },
        };

    private static Dictionary<string, IDictionary<string, bool>> AnyInstanceLabelFilter() =>
        new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
        {
            ["label"] = new Dictionary<string, bool>(StringComparer.Ordinal)
            {
                [DockerProviderConstants.InstanceLabelKey] = true,
            },
        };

    private static bool HasInstanceLabel(ContainerListResponse container, Guid instanceId) =>
        container.Labels is not null
        && container.Labels.TryGetValue(DockerProviderConstants.InstanceLabelKey, out var value)
        && string.Equals(value, instanceId.ToString("D"), StringComparison.Ordinal);

    private static bool IsRunningListState(ContainerListResponse container) =>
        string.Equals(container.State, "running", StringComparison.OrdinalIgnoreCase);
}
