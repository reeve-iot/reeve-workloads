using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Docker.DotNet;
using Docker.DotNet.Models;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

namespace Reeve.Workloads.Providers.Docker;

internal interface IDockerVolumeGroupOwnership
{
    Task<DockerOperationResult> EnsureAsync(IDockerClient client, WorkloadDesiredSpec spec, CancellationToken cancellationToken);

    Task<DockerOperationResult> HandOverAsync(IDockerClient client, DockerVolumeHandOver handOver, CancellationToken cancellationToken);

    Task<DockerOperationResult> MakeScratchWritableAsync(
        IDockerClient client, Guid instanceId, string containerId, IReadOnlyList<string> paths, CancellationToken cancellationToken);
}

internal sealed record DockerVolumeHandOver(Guid InstanceId, string WorkloadId, int Group, IReadOnlyList<DockerNamedVolume> Volumes)
{
    public string? StartingContainerId { get; init; }
}

internal readonly record struct DockerNamedVolume(string Name, string MountPath);

internal sealed class DockerVolumeGroupOwnership : IDockerVolumeGroupOwnership
{
    public const string HelperMarkerLabelKey = "dev.reeve-iot.volume-ownership";

    public const string HelperMarkerLabelValue = "fs-group";

    private static readonly TimeSpan DefaultRunTimeout = TimeSpan.FromSeconds(200);

    private const long WalkFailedExitCode = 1;

    private const long HelperMemoryBytes = 128L * 1024 * 1024;
    private const long HelperPidsLimit = 64;
    private const long HelperNanoCpus = 500_000_000;

    public const string HelperInstanceLabelKey = "dev.reeve-iot.volume-ownership.instance";

    /// <summary>The helper runs as root in the volume group with CHOWN, FOWNER and DAC_OVERRIDE, so it runs a fixed
    /// image pinned by digest (busybox 1.37.0), never the publisher's workload image, whose <c>/bin/sh</c> could be
    /// anything.</summary>
    public const string TrustedHelperImage =
        "docker.io/library/busybox@sha256:a7dbc319b1438115a207e11930dc4bb3e643dcb3ec0bdd694bb36cd8fad289ec";

    private readonly TimeSpan _runTimeout;

    private readonly string _helperImage;

    public DockerVolumeGroupOwnership()
        : this(DefaultRunTimeout)
    {
    }

    internal DockerVolumeGroupOwnership(TimeSpan runTimeout, string helperImage = TrustedHelperImage)
    {
        _runTimeout = runTimeout;
        _helperImage = helperImage;
    }

    private const long LogByteCap = 16 * 1024;

    internal const string WalkAlways = "always";

    internal const string WalkUnmarked = "unmarked";

    internal const string Script = """
        gid="$1"; walk="$2"; shift 2
        for t in find chgrp chmod; do command -v "$t" >/dev/null 2>&1 || exit 127; done
        rc=0
        for d in "$@"; do
          if [ "$walk" = always ] || [ -z "$(find "$d" -maxdepth 0 -group "$gid" -perm -2070 2>/dev/null)" ]; then
            ok=1
            chmod g-s "$d" || ok=0
            find "$d" -mindepth 1 -xdev ! -group "$gid" -exec chgrp -h "$gid" {} + || ok=0
            find "$d" -mindepth 1 -xdev -type d ! -perm -2070 -exec chmod g+rwxs {} + || ok=0
            find "$d" -mindepth 1 -xdev ! -type d ! -type l ! -perm -060 -exec chmod g+rw {} + || ok=0
            if [ "$ok" = 1 ]; then
              chgrp "$gid" "$d" && chmod g+rwxs "$d" || ok=0
            fi
            [ "$ok" = 1 ] || rc=1
          fi
        done
        exit $rc
        """;

    public Task<DockerOperationResult> EnsureAsync(
        IDockerClient client, WorkloadDesiredSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(spec);

        return spec.Privileges?.FsGroup is { } fsGroup
            ? HandOverAsync(
                client,
                new DockerVolumeHandOver(
                    spec.InstanceId,
                    spec.WorkloadId,
                    fsGroup,
                    spec.Volumes.Select(v => new DockerNamedVolume(v.ResourceName, v.MountPath)).ToList()),
                cancellationToken)
            : Task.FromResult(DockerOperationResult.Ok());
    }

    public async Task<DockerOperationResult> HandOverAsync(
        IDockerClient client, DockerVolumeHandOver handOver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(handOver);

        if (handOver.Volumes.Count == 0)
        {
            return DockerOperationResult.Ok();
        }

        var helper = new HelperContainer();
        try
        {
            return await RunHelperAsync(client, handOver, helper, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DockerApiException ex)
        {
            return DockerOperationResult.Fail(
                ex.StatusCode >= HttpStatusCode.InternalServerError ? DockerFailureKind.Error : DockerFailureKind.Rejected,
                $"the volume-ownership helper could not run: {Summarize(ex.Message)}");
        }
        catch (Exception ex)
        {
            return DockerOperationResult.Fail(DockerFailureKind.Unreachable, $"the volume-ownership helper could not run: {Summarize(ex.Message)}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(helper.ContainerId))
            {
                await SafeRemoveAsync(client, helper.ContainerId).ConfigureAwait(false);
            }
        }
    }

    public async Task<DockerOperationResult> MakeScratchWritableAsync(
        IDockerClient client, Guid instanceId, string containerId, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerId);
        ArgumentNullException.ThrowIfNull(paths);

        if (paths.Count == 0)
        {
            return DockerOperationResult.Ok();
        }

        var helper = new HelperContainer();
        try
        {
            var inspected = await client.Containers.InspectContainerAsync(containerId, cancellationToken).ConfigureAwait(false);
            var volumeNames = ScratchVolumeNames(inspected, paths);
            if (volumeNames is null)
            {
                return DockerOperationResult.Fail(
                    DockerFailureKind.Error, "the disk scratch volumes of the created container could not be found.");
            }

            await RemoveLeftoverHelpersAsync(client, instanceId, cancellationToken).ConfigureAwait(false);
            if (await EnsureHelperImageAsync(client, _helperImage, cancellationToken).ConfigureAwait(false) is { } imageMissing)
            {
                return imageMissing;
            }

            var created = await client.Containers
                .CreateContainerAsync(BuildScratchHelper(_helperImage, instanceId, volumeNames), cancellationToken)
                .ConfigureAwait(false);
            helper.ContainerId = created?.ID;
            if (string.IsNullOrEmpty(helper.ContainerId))
            {
                return DockerOperationResult.Fail(DockerFailureKind.Error, "the scratch-directory helper container could not be created.");
            }

            await client.Containers
                .StartContainerAsync(helper.ContainerId, new ContainerStartParameters(), cancellationToken)
                .ConfigureAwait(false);

            var exit = await WaitForExitAsync(client, helper.ContainerId, cancellationToken).ConfigureAwait(false);
            if (exit is { StatusCode: 0 } && string.IsNullOrEmpty(exit.Error?.Message))
            {
                return DockerOperationResult.Ok();
            }

            var detail = exit is null ? string.Empty : await ReadLogAsync(client, helper.ContainerId, cancellationToken).ConfigureAwait(false);
            return DockerOperationResult.Fail(
                DockerFailureKind.Error,
                exit is null
                    ? $"making the disk scratch directories writable did not finish within {_runTimeout.TotalSeconds:0} seconds."
                    : $"making the disk scratch directories writable failed (exit {exit.StatusCode.ToString(CultureInfo.InvariantCulture)}). "
                        + $"The helper image '{_helperImage}' must provide sh and chmod." + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DockerOperationResult.Fail(
                ex switch
                {
                    DockerApiException { StatusCode: < HttpStatusCode.InternalServerError } => DockerFailureKind.Rejected,
                    DockerApiException => DockerFailureKind.Error,
                    _ => DockerFailureKind.Unreachable,
                },
                $"the scratch-directory helper could not run: {Summarize(ex.Message)}");
        }
        finally
        {
            if (!string.IsNullOrEmpty(helper.ContainerId))
            {
                await SafeRemoveAsync(client, helper.ContainerId).ConfigureAwait(false);
            }
        }
    }

    internal const string ScratchScript = """
        command -v chmod >/dev/null 2>&1 || exit 127
        chmod 1777 "$@"
        """;

    private static List<string>? ScratchVolumeNames(ContainerInspectResponse? inspected, IReadOnlyList<string> paths)
    {
        var names = new List<string>();
        foreach (var path in paths)
        {
            var name = inspected?.Mounts?.FirstOrDefault(mount => string.Equals(mount.Destination, path, StringComparison.Ordinal))?.Name;
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            names.Add(name);
        }

        return names;
    }

    internal static CreateContainerParameters BuildScratchHelper(string image, Guid instanceId, IReadOnlyList<string> volumeNames)
    {
        var targets = volumeNames.Select((_, index) => $"/s/{index.ToString(CultureInfo.InvariantCulture)}").ToList();
        var entrypoint = new List<string> { "/bin/sh", "-c", ScratchScript, "reeve-scratch-writable" };
        entrypoint.AddRange(targets);

        return new CreateContainerParameters
        {
            Image = image,
            Name = $"reeve-volown-{Guid.NewGuid():N}",
            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HelperMarkerLabelKey] = "scratch",
                [HelperInstanceLabelKey] = instanceId.ToString("D"),
                [DockerProviderConstants.ManagedByLabelKey] = DockerProviderConstants.ManagedByLabelValue,
            },
            Entrypoint = entrypoint,
            Cmd = new List<string>(),
            User = "0",
            WorkingDir = "/",
            HostConfig = new HostConfig
            {
                Mounts = volumeNames
                    .Select((name, index) => new Mount { Type = "volume", Source = name, Target = targets[index] })
                    .ToList(),
                NetworkMode = "none",
                ReadonlyRootfs = true,
                CapDrop = new List<string> { "ALL" },
                CapAdd = new List<string> { "FOWNER" },
                SecurityOpt = new List<string> { "no-new-privileges" },
                Memory = HelperMemoryBytes,
                MemorySwap = HelperMemoryBytes,
                PidsLimit = HelperPidsLimit,
                NanoCPUs = HelperNanoCpus,
                AutoRemove = false,
            },
        };
    }

    private async Task<DockerOperationResult> RunHelperAsync(
        IDockerClient client, DockerVolumeHandOver handOver, HelperContainer helper, CancellationToken cancellationToken)
    {
        await RemoveLeftoverHelpersAsync(client, handOver.InstanceId, cancellationToken).ConfigureAwait(false);
        if (await EnsureHelperImageAsync(client, _helperImage, cancellationToken).ConfigureAwait(false) is { } imageMissing)
        {
            return imageMissing;
        }

        var walk = handOver.StartingContainerId is { } starting
            && !await ReplacesOnlyTheSameImageAndUserAsync(client, handOver.InstanceId, starting, cancellationToken).ConfigureAwait(false)
                ? WalkAlways
                : WalkUnmarked;
        var created = await client.Containers
            .CreateContainerAsync(BuildHelper(_helperImage, handOver, walk), cancellationToken)
            .ConfigureAwait(false);
        helper.ContainerId = created?.ID;
        if (string.IsNullOrEmpty(helper.ContainerId))
        {
            return DockerOperationResult.Fail(DockerFailureKind.Error, "the volume-ownership helper container could not be created.");
        }

        await client.Containers
            .StartContainerAsync(helper.ContainerId, new ContainerStartParameters(), cancellationToken)
            .ConfigureAwait(false);

        var exit = await WaitForExitAsync(client, helper.ContainerId, cancellationToken).ConfigureAwait(false);
        if (exit is null)
        {
            return DockerOperationResult.Fail(
                DockerFailureKind.Error,
                $"giving volumes to group {handOver.Group.ToString(CultureInfo.InvariantCulture)} did not finish within "
                + $"{_runTimeout.TotalSeconds:0} seconds; the next apply carries on from where it stopped.");
        }

        return await OutcomeOfAsync(client, handOver, helper.ContainerId, exit, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ReplacesOnlyTheSameImageAndUserAsync(
        IDockerClient client, Guid instanceId, string startingContainerId, CancellationToken cancellationToken)
    {
        var owned = await ListLabelledAsync(client, DockerProviderConstants.InstanceLabelKey, instanceId, cancellationToken)
            .ConfigureAwait(false);
        var replaced = owned.Where(container => !string.Equals(container.ID, startingContainerId, StringComparison.Ordinal)).ToList();
        if (replaced.Count == 0)
        {
            return false;
        }

        var starting = await ImageAndUserOfAsync(client, startingContainerId, cancellationToken).ConfigureAwait(false);
        foreach (var container in replaced)
        {
            if (await ImageAndUserOfAsync(client, container.ID, cancellationToken).ConfigureAwait(false) != starting)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<(string? ImageId, string? User)> ImageAndUserOfAsync(
        IDockerClient client, string containerId, CancellationToken cancellationToken)
    {
        var inspected = await client.Containers.InspectContainerAsync(containerId, cancellationToken).ConfigureAwait(false);
        return (inspected?.Image, inspected?.Config?.User);
    }

    private async Task<ContainerWaitResponse?> WaitForExitAsync(
        IDockerClient client, string containerId, CancellationToken cancellationToken)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(_runTimeout);
        try
        {
            return await client.Containers.WaitContainerAsync(containerId, waitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<DockerOperationResult> OutcomeOfAsync(
        IDockerClient client,
        DockerVolumeHandOver handOver,
        string containerId,
        ContainerWaitResponse exit,
        CancellationToken cancellationToken)
    {
        if (exit.StatusCode == 0 && string.IsNullOrEmpty(exit.Error?.Message))
        {
            return DockerOperationResult.Ok();
        }

        var detail = await ReadLogAsync(client, containerId, cancellationToken).ConfigureAwait(false);
        if (exit.StatusCode == WalkFailedExitCode && string.IsNullOrEmpty(exit.Error?.Message))
        {
            return DockerOperationResult.Fail(
                DockerFailureKind.Error,
                $"giving the volumes of workload '{handOver.WorkloadId}' to group {handOver.Group.ToString(CultureInfo.InvariantCulture)} did not complete "
                + "(a file may have changed during the walk); the next apply redoes it."
                + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail));
        }

        return DockerOperationResult.Fail(
            DockerFailureKind.Rejected,
            $"giving the volumes of workload '{handOver.WorkloadId}' to group {handOver.Group.ToString(CultureInfo.InvariantCulture)} failed "
            + $"(exit {exit.StatusCode.ToString(CultureInfo.InvariantCulture)}{(string.IsNullOrEmpty(exit.Error?.Message) ? string.Empty : ", " + Summarize(exit.Error.Message))}). "
            + $"The helper image '{_helperImage}' must provide sh, find, chgrp and chmod."
            + (string.IsNullOrWhiteSpace(detail) ? string.Empty : " " + detail));
    }

    private sealed class HelperContainer
    {
        public string? ContainerId { get; set; }
    }

    internal static CreateContainerParameters BuildHelper(string image, DockerVolumeHandOver handOver, string walk)
    {
        var group = handOver.Group.ToString(CultureInfo.InvariantCulture);
        var entrypoint = new List<string> { "/bin/sh", "-c", Script, "reeve-volume-ownership", group, walk };
        entrypoint.AddRange(handOver.Volumes.Select(v => v.MountPath));

        return new CreateContainerParameters
        {
            Image = image,
            Name = $"reeve-volown-{Guid.NewGuid():N}",
            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HelperMarkerLabelKey] = HelperMarkerLabelValue,
                [HelperInstanceLabelKey] = handOver.InstanceId.ToString("D"),
                [DockerProviderConstants.ManagedByLabelKey] = DockerProviderConstants.ManagedByLabelValue,
            },
            Entrypoint = entrypoint,
            Cmd = new List<string>(),
            User = $"0:{group}",
            WorkingDir = "/",
            HostConfig = new HostConfig
            {
                Mounts = handOver.Volumes
                    .Select(v => new Mount
                    {
                        Type = "volume",
                        Source = v.Name,
                        Target = v.MountPath,
                        VolumeOptions = new VolumeOptions { NoCopy = true },
                    })
                    .ToList(),
                NetworkMode = "none",
                ReadonlyRootfs = true,
                CapDrop = new List<string> { "ALL" },
                CapAdd = new List<string> { "CHOWN", "FOWNER", "DAC_OVERRIDE" },
                SecurityOpt = new List<string> { "no-new-privileges" },
                Memory = HelperMemoryBytes,
                MemorySwap = HelperMemoryBytes,
                PidsLimit = HelperPidsLimit,
                NanoCPUs = HelperNanoCpus,
                AutoRemove = false,
            },
        };
    }

    private static async Task<DockerOperationResult?> EnsureHelperImageAsync(
        IDockerClient client, string image, CancellationToken cancellationToken)
    {
        try
        {
            await client.Images.InspectImageAsync(image, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
        }

        try
        {
            var parsed = DockerRegistryAuth.ParseReference(image);
            var pullErrors = new PullErrorCapture();
            await client.Images.CreateImageAsync(
                new ImagesCreateParameters { FromImage = parsed.FromImage, Tag = parsed.Tag },
                authConfig: null,
                pullErrors,
                cancellationToken).ConfigureAwait(false);
            return pullErrors.Message is null ? null : ImageRefusal(DockerFailureKind.Rejected, image, pullErrors.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ImageRefusal(
                DockerImagePuller.IsConnectivityFailure(ex) ? DockerFailureKind.Unreachable : DockerFailureKind.Rejected,
                image,
                ex.Message);
        }
    }

    private sealed class PullErrorCapture : IProgress<JSONMessage>
    {
        public string? Message { get; private set; }

        public void Report(JSONMessage value)
        {
            if (!string.IsNullOrWhiteSpace(value?.Error?.Message))
            {
                Message = value.Error.Message;
            }
        }
    }

    private static DockerOperationResult ImageRefusal(DockerFailureKind kind, string image, string? detail)
        => DockerOperationResult.Fail(
            kind,
            $"the helper image '{image}' is not in the Docker daemon and could not be pulled ({Summarize(detail)}). "
            + "Load it into the daemon (docker load) or allow the daemon to pull it.");

    private static async Task RemoveLeftoverHelpersAsync(IDockerClient client, Guid instanceId, CancellationToken cancellationToken)
    {
        foreach (var leftover in await ListLabelledAsync(client, HelperInstanceLabelKey, instanceId, cancellationToken).ConfigureAwait(false))
        {
            await SafeRemoveAsync(client, leftover.ID).ConfigureAwait(false);
        }
    }

    private static async Task<IList<ContainerListResponse>> ListLabelledAsync(
        IDockerClient client, string labelKey, Guid instanceId, CancellationToken cancellationToken)
        => await client.Containers.ListContainersAsync(
            new ContainersListParameters
            {
                All = true,
                Filters = new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
                {
                    ["label"] = new Dictionary<string, bool>(StringComparer.Ordinal)
                    {
                        [$"{labelKey}={instanceId:D}"] = true,
                    },
                },
            },
            cancellationToken).ConfigureAwait(false) ?? [];

    private static async Task<string> ReadLogAsync(IDockerClient client, string containerId, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = await client.Containers
                .GetContainerLogsAsync(
                    containerId,
                    new ContainerLogsParameters { ShowStdout = true, ShowStderr = true, Follow = false, Tail = "20" },
                    cancellationToken)
                .ConfigureAwait(false);
            return Summarize(await DockerLogReader.DemuxToTextAsync(stream, cancellationToken, LogByteCap).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static async Task SafeRemoveAsync(IDockerClient client, string containerId)
    {
        await client.Containers
            .RemoveContainerAsync(containerId, new ContainerRemoveParameters { Force = true, RemoveVolumes = false }, CancellationToken.None)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static string Summarize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(no detail)";
        }

        var single = text.Trim().ReplaceLineEndings(" ");
        const int cap = 300;
        return single.Length <= cap ? single : single[..cap] + "…";
    }
}
