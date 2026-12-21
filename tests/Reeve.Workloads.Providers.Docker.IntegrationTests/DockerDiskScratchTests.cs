using System.Net;
using Docker.DotNet;
using Docker.DotNet.Models;
using AwesomeAssertions;
using Reeve.Workloads.Providers.Docker;

namespace Reeve.Workloads.Providers.Docker.IntegrationTests;

[Collection(DockerIntegrationCollection.Name)]
public sealed class DockerDiskScratchTests
{
    private const string BusyboxImage = "busybox:latest";

    private readonly DockerDaemonFixture _docker;

    public DockerDiskScratchTests(DockerDaemonFixture docker) => _docker = docker;

    [Fact]
    public async Task A_non_root_container_writes_its_disk_scratch_directory_and_the_volume_goes_with_the_container()
    {
        _docker.EnsureAvailable();
        var client = _docker.Client!;
        Assert.SkipUnless(await EnsureBusyboxAsync(client), $"'{BusyboxImage}' unavailable and not pullable on this runner.");

        var manager = new DockerContainerManager();
        var parameters = new CreateContainerParameters
        {
            Image = BusyboxImage,
            User = "1234:1234",
            Entrypoint = new List<string> { "sh", "-c", "touch /scratch/probe && mkdir /scratch/dir && touch /scratch/dir/probe" },
            Labels = new Dictionary<string, string>(_docker.BuildLabels())
            {
                [DockerProviderConstants.InstanceLabelKey] = Guid.NewGuid().ToString("D"),
            },
            HostConfig = new HostConfig
            {
                Mounts = new List<Mount> { new() { Type = "volume", Target = "/scratch" } },
                NetworkMode = "none",
            },
        };

        var started = await manager.CreateAndStartAsync(client, parameters, CancellationToken.None);
        SkipWhenTheHelperImageIsMissing(started);
        started.Succeeded.Should().BeTrue(started.Message);

        var containerId = started.Container!.Id;
        try
        {
            var exit = await client.Containers.WaitContainerAsync(containerId, CancellationToken.None);
            exit.StatusCode.Should().Be(0, "a non-root user can write the disk scratch directory the way it can write an emptyDir");

            var inspected = await client.Containers.InspectContainerAsync(containerId, CancellationToken.None);
            var volumeName = inspected.Mounts.Should().ContainSingle(mount => mount.Destination == "/scratch").Which.Name;
            volumeName.Should().NotBeNullOrEmpty();

            (await manager.RemoveContainerAsync(client, containerId, CancellationToken.None)).Succeeded.Should().BeTrue();

            await FluentActions.Awaiting(() => client.Volumes.InspectAsync(volumeName, CancellationToken.None))
                .Should().ThrowAsync<DockerApiException>()
                .Where(exception => exception.StatusCode == HttpStatusCode.NotFound, "the scratch volume is removed with its container");
        }
        finally
        {
            try
            {
                await client.Containers.RemoveContainerAsync(
                    containerId, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            }
            catch (DockerApiException)
            {
            }
        }
    }

    [Fact]
    public async Task A_disk_scratch_directory_over_a_path_the_image_fills_starts_empty_and_a_non_root_user_writes_it()
    {
        _docker.EnsureAvailable();
        var client = _docker.Client!;
        Assert.SkipUnless(await EnsureBusyboxAsync(client), $"'{BusyboxImage}' unavailable and not pullable on this runner.");

        var manager = new DockerContainerManager();
        var parameters = new CreateContainerParameters
        {
            Image = BusyboxImage,
            User = "1234:1234",
            Entrypoint = new List<string> { "sh", "-c", "test -z \"$(ls -A /etc)\" && touch /etc/probe" },
            Labels = new Dictionary<string, string>(_docker.BuildLabels())
            {
                [DockerProviderConstants.InstanceLabelKey] = Guid.NewGuid().ToString("D"),
            },
            HostConfig = new HostConfig
            {
                Mounts = new List<Mount> { new() { Type = "volume", Target = "/etc", VolumeOptions = new VolumeOptions { NoCopy = true } } },
                NetworkMode = "none",
            },
        };

        var started = await manager.CreateAndStartAsync(client, parameters, CancellationToken.None);
        SkipWhenTheHelperImageIsMissing(started);
        started.Succeeded.Should().BeTrue(started.Message);

        var containerId = started.Container!.Id;
        try
        {
            var exit = await client.Containers.WaitContainerAsync(containerId, CancellationToken.None);
            exit.StatusCode.Should().Be(0, "the directory is empty although the image has files at that path, and is writable by the non-root user");
        }
        finally
        {
            try
            {
                await client.Containers.RemoveContainerAsync(
                    containerId, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            }
            catch (DockerApiException)
            {
            }
        }
    }

    private static void SkipWhenTheHelperImageIsMissing(DockerContainerMutationResult started)
        => Assert.SkipWhen(
            !started.Succeeded && started.Message?.Contains(DockerVolumeGroupOwnership.TrustedHelperImage, StringComparison.Ordinal) == true,
            $"the scratch helper image is not reachable on this runner: {started.Message}");

    private static async Task<bool> EnsureBusyboxAsync(IDockerClient client)
    {
        try
        {
            await client.Images.InspectImageAsync(BusyboxImage, CancellationToken.None);
            return true;
        }
        catch (DockerApiException)
        {
        }

        try
        {
            await client.Images.CreateImageAsync(
                new ImagesCreateParameters { FromImage = "busybox", Tag = "latest" },
                authConfig: null,
                new Progress<JSONMessage>(),
                CancellationToken.None);
            await client.Images.InspectImageAsync(BusyboxImage, CancellationToken.None);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
