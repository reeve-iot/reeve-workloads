using System.Text;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Providers.Docker;

namespace Reeve.Workloads.Providers.Docker.IntegrationTests;

[Collection(DockerIntegrationCollection.Name)]
public sealed class DockerVolumeGroupFirstStartTests : IAsyncLifetime
{
    private const string BusyboxImage = "busybox:latest";
    private const int WorkloadUser = 2000;
    private const int VolumeGroup = 2000;

    private readonly DockerDaemonFixture _docker;
    private readonly DockerVolumeManager _volumes = new();
    private readonly DockerContainerManager _containers = new();
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly string _image = $"reeve-it-volume-group:{Guid.NewGuid():N}";
    private readonly string _nextImage = $"reeve-it-volume-group:{Guid.NewGuid():N}";
    private readonly string _volumeName = $"reeve-it-volume-group-{Guid.NewGuid():N}";

    public DockerVolumeGroupFirstStartTests(DockerDaemonFixture docker) => _docker = docker;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_docker.Client is not { } client)
        {
            return;
        }

        foreach (var container in await _containers.FindContainersAsync(client, WorkloadRef.FromDesiredSpec(Spec()), CancellationToken.None))
        {
            await _containers.RemoveContainerAsync(client, container.Id, CancellationToken.None);
        }

        await IgnoreMissingAsync(() => client.Volumes.RemoveAsync(_volumeName, force: true, CancellationToken.None));
        foreach (var image in new[] { _image, _nextImage })
        {
            await IgnoreMissingAsync(() => client.Images.DeleteImageAsync(image, new ImageDeleteParameters { Force = true }, CancellationToken.None));
        }
    }

    [Fact]
    public async Task A_non_root_user_writes_a_new_volume_mounted_over_a_directory_the_image_gives_to_another_user()
    {
        var client = await PrepareImageAsync("mkdir /data && chown 1000:1000 /data && chmod 755 /data");

        var exitCode = await DeployAndWaitAsync(client, "mkdir /data/store && touch /data/store/first");

        exitCode.Should().Be(0, "the volume group owns the volume on the first start, whoever owns the directory in the image");
    }

    [Fact]
    public async Task The_files_an_image_puts_in_a_new_volume_stay_and_belong_to_the_volume_group()
    {
        var client = await PrepareImageAsync(
            "mkdir -p /data/conf && echo seeded > /data/conf/default && chown -R 1000:1000 /data && chmod -R go-w /data");

        var exitCode = await DeployAndWaitAsync(
            client, "grep -q seeded /data/conf/default && echo changed >> /data/conf/default && touch /data/conf/own");

        exitCode.Should().Be(0, "the image's files reach the empty volume and the volume group can write them");
    }

    [Fact]
    public async Task A_new_volume_over_a_directory_that_the_helper_image_also_has_gets_the_files_of_the_workload_image()
    {
        var client = await PrepareImageAsync("echo seeded > /var/marker");

        var exitCode = await DeployAndWaitAsync(client, "grep -q seeded /var/marker && touch /var/first", mountPath: "/var");

        exitCode.Should().Be(0, "the ownership helper leaves an empty volume empty, so the workload's own image fills it");
    }

    [Fact]
    public async Task A_container_that_was_created_but_never_started_gets_its_volume_handed_over_before_it_starts()
    {
        var client = await PrepareImageAsync("mkdir /data && chown 1000:1000 /data && chmod 755 /data");
        var spec = Spec();
        (await _volumes.EnsureVolumesAsync(client, spec, new DockerProviderSettings(), CancellationToken.None)).Succeeded.Should().BeTrue();
        var parameters = Render(spec, "touch /data/first && exec sleep 300");
        await client.Containers.CreateContainerAsync(parameters, CancellationToken.None);
        var interrupted = await _containers.FindContainerAsync(client, WorkloadRef.FromDesiredSpec(spec), CancellationToken.None);

        var applied = await new DockerJournaledRecreate(_containers).RecreateAsync(
            client,
            spec,
            interrupted!,
            parameters,
            new DockerRollbackCoordinator(),
            CancellationToken.None);

        applied.Succeeded.Should().BeTrue(applied.Message);
    }

    [Fact]
    public async Task What_the_workload_creates_in_its_volume_belongs_to_the_volume_group()
    {
        var client = await PrepareImageAsync("true");

        var exitCode = await DeployAndWaitAsync(
            client,
            "[ -g /data ] && touch /data/file && mkdir /data/dir && touch /data/dir/nested "
            + $"&& [ \"$(stat -c %g /data/file /data/dir /data/dir/nested | sort -u)\" = {VolumeGroup} ]");

        exitCode.Should().Be(0, "the setgid bit gives new files the volume group, although the process has another primary group");
    }

    [Fact]
    public async Task A_volume_handed_over_before_is_not_walked_again_when_the_same_user_replaces_the_workload()
    {
        var client = await PrepareImageAsync("true");
        var spec = Spec();
        await DeployAndReadFirstOutputAsync(client, spec, "trap 'exit 0' TERM; echo ready; sleep 300 & wait");
        (await RunOnVolumeAsync(client, "touch /data/outsider && chown 0:0 /data/outsider && chmod 600 /data/outsider")).Should().Be(0);

        await ReplaceAndReadFirstOutputAsync(client, spec with { SpecHash = $"{spec.SpecHash}-next" }, "trap 'exit 0' TERM; echo ready; sleep 300 & wait");

        (await RunOnVolumeAsync(client, "[ \"$(stat -c %a:%g /data/outsider)\" = 600:0 ]"))
            .Should().Be(0, "a walk would have given the file to the volume group");
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1000, VolumeGroup)]
    public async Task A_new_user_writes_what_the_previous_user_wrote_until_it_stopped(int previousUser, int? previousGroup)
    {
        var client = await PrepareImageAsync("true");
        var spec = Spec();
        var previous = spec with { Privileges = new ResolvedPrivileges { RunAsUser = previousUser, FsGroup = previousGroup } };
        await DeployAndReadFirstOutputAsync(
            client,
            previous,
            "trap 'echo previous > /data/last; exit 0' TERM; echo previous > /data/first; echo ready; sleep 300 & wait");

        var output = await ReplaceAndReadFirstOutputAsync(
            client,
            spec with { SpecHash = $"{spec.SpecHash}-next" },
            "if echo next >> /data/first && echo next >> /data/last; then echo written; else echo refused; fi; exec sleep 300");

        output.Should().Contain("written");
        (await RunOnVolumeAsync(client, "grep -q previous /data/first && grep -q previous /data/last"))
            .Should().Be(0, "control: the previous version wrote both files, the second one while it was stopping");
    }

    [Fact]
    public async Task A_new_image_that_gives_the_same_user_name_another_uid_writes_what_the_previous_image_wrote()
    {
        await PrepareImageAsync("adduser -D -H -u 1000 service", "USER service");
        var client = await PrepareImageAsync("adduser -D -H -u 3000 service", "USER service", _nextImage);
        var spec = Spec() with { Privileges = new ResolvedPrivileges { FsGroup = VolumeGroup } };
        await DeployAndReadFirstOutputAsync(
            client, spec, "trap 'exit 0' TERM; echo previous > /data/first; echo \"uid $(id -u)\"; sleep 300 & wait");

        var output = await ReplaceAndReadFirstOutputAsync(
            client,
            spec with { Image = _nextImage, SpecHash = $"{spec.SpecHash}-next" },
            "if echo next >> /data/first; then echo \"written by $(id -u)\"; else echo refused; fi; exec sleep 300");

        output.Should().Contain("written by 3000");
        (await RunOnVolumeAsync(client, "[ \"$(stat -c %u /data/first)\" = 1000 ]"))
            .Should().Be(0, "control: the previous image wrote the file as another uid");
    }

    private async Task<IDockerClient> PrepareImageAsync(string script, string? change = null, string? image = null)
    {
        image ??= _image;
        _docker.EnsureAvailable();
        var client = _docker.Client!;
        Assert.SkipUnless(await EnsureImageAsync(client, BusyboxImage), $"'{BusyboxImage}' unavailable and not pullable on this runner.");
        Assert.SkipUnless(
            await EnsureImageAsync(client, DockerVolumeGroupOwnership.TrustedHelperImage),
            "the volume-ownership helper image is unavailable and not pullable on this runner.");

        var builder = await client.Containers.CreateContainerAsync(
            new CreateContainerParameters
            {
                Image = BusyboxImage,
                Entrypoint = ["sh", "-c", script],
                Labels = new Dictionary<string, string>(_docker.BuildLabels()),
                HostConfig = new HostConfig { NetworkMode = "none" },
            },
            CancellationToken.None);
        try
        {
            await client.Containers.StartContainerAsync(builder.ID, new ContainerStartParameters(), CancellationToken.None);
            (await client.Containers.WaitContainerAsync(builder.ID, CancellationToken.None)).StatusCode.Should().Be(0);

            var separator = image.LastIndexOf(':');
            await client.Images.CommitContainerChangesAsync(
                new CommitContainerChangesParameters
                {
                    ContainerID = builder.ID,
                    RepositoryName = image[..separator],
                    Tag = image[(separator + 1)..],
                    Changes = change is null ? [] : [change],
                },
                CancellationToken.None);
        }
        finally
        {
            await client.Containers.RemoveContainerAsync(builder.ID, new ContainerRemoveParameters { Force = true }, CancellationToken.None);
        }

        return client;
    }

    private async Task<long> DeployAndWaitAsync(IDockerClient client, string script, string mountPath = "/data")
    {
        var spec = Spec(mountPath);
        var ensured = await _volumes.EnsureVolumesAsync(client, spec, new DockerProviderSettings(), CancellationToken.None);
        ensured.Succeeded.Should().BeTrue(ensured.Message);

        var started = await _containers.CreateAndStartAsync(client, Render(spec, script), CancellationToken.None);
        started.Succeeded.Should().BeTrue(started.Message);

        return (await client.Containers.WaitContainerAsync(started.Container!.Id, CancellationToken.None)).StatusCode;
    }

    private async Task<string> DeployAndReadFirstOutputAsync(IDockerClient client, WorkloadDesiredSpec spec, string script)
    {
        (await _volumes.EnsureVolumesAsync(client, spec, new DockerProviderSettings(), CancellationToken.None)).Succeeded.Should().BeTrue();
        var started = await _containers.CreateAndStartAsync(client, Render(spec, script), CancellationToken.None);
        started.Succeeded.Should().BeTrue(started.Message);

        return await ReadFirstOutputAsync(client, started.Container!.Id);
    }

    private async Task<string> ReplaceAndReadFirstOutputAsync(IDockerClient client, WorkloadDesiredSpec spec, string script)
    {
        (await _volumes.EnsureVolumesAsync(client, spec, new DockerProviderSettings(), CancellationToken.None)).Succeeded.Should().BeTrue();
        var reference = WorkloadRef.FromDesiredSpec(spec);
        var current = await _containers.FindContainerAsync(client, reference, CancellationToken.None);

        var applied = await new DockerJournaledRecreate(_containers).RecreateAsync(
            client, spec, current!, Render(spec, script), new DockerRollbackCoordinator(), CancellationToken.None);
        applied.Succeeded.Should().BeTrue(applied.Message);

        var replacement = await _containers.FindContainerAsync(client, reference, CancellationToken.None);
        replacement!.Id.Should().NotBe(current!.Id);
        return await ReadFirstOutputAsync(client, replacement.Id);
    }

    private static async Task<string> ReadFirstOutputAsync(IDockerClient client, string containerId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var logs = await client.Containers.GetContainerLogsAsync(
            containerId,
            new ContainerLogsParameters { ShowStdout = true, ShowStderr = true, Follow = true },
            cts.Token);
        var buffer = new byte[4096];
        var read = await logs.ReadOutputAsync(buffer, 0, buffer.Length, cts.Token);
        return Encoding.UTF8.GetString(buffer, 0, read.Count);
    }

    private async Task<long> RunOnVolumeAsync(IDockerClient client, string script)
    {
        var created = await client.Containers.CreateContainerAsync(
            new CreateContainerParameters
            {
                Image = BusyboxImage,
                User = "0",
                Entrypoint = ["sh", "-c", script],
                Labels = new Dictionary<string, string>(_docker.BuildLabels()),
                HostConfig = new HostConfig
                {
                    Mounts = [new Mount { Type = "volume", Source = _volumeName, Target = "/data" }],
                    NetworkMode = "none",
                },
            },
            CancellationToken.None);
        try
        {
            await client.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), CancellationToken.None);
            return (await client.Containers.WaitContainerAsync(created.ID, CancellationToken.None)).StatusCode;
        }
        finally
        {
            await client.Containers.RemoveContainerAsync(created.ID, new ContainerRemoveParameters { Force = true }, CancellationToken.None);
        }
    }

    private CreateContainerParameters Render(WorkloadDesiredSpec spec, string script)
    {
        var parameters = _containers.BuildContainerParameters(new DockerContainerRenderContext
        {
            Spec = spec,
            ContainerName = spec.ResourceName,
            Credentials = new Dictionary<string, string>(),
            SharedNetworkName = "none",
            Privilege = new DockerPrivilegeRenderer().RenderPrivileges(spec),
            Resource = new DockerResourceRenderer().RenderResources(spec),
            NetworkHostConfig = new HostConfig { NetworkMode = "none" },
        });
        parameters.Entrypoint = ["sh", "-c", script];
        parameters.HostConfig!.RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.No };
        foreach (var label in _docker.BuildLabels())
        {
            parameters.Labels![label.Key] = label.Value;
        }

        return parameters;
    }

    private WorkloadDesiredSpec Spec(string mountPath = "/data") => new()
    {
        GroupInstanceId = _instanceId,
        GroupId = "com.reeve.volume-group-test",
        WorkloadId = "bridge",
        InstanceId = _instanceId,
        Inst8 = _instanceId.ToString("N")[..8],
        Provider = DockerProvider.Id,
        ResourceName = $"reeve-it-volume-group-{_instanceId:N}",
        SecretName = $"reeve-it-volume-group-{_instanceId:N}",
        Labels = new Dictionary<string, string>(),
        Image = _image,
        Kind = WorkloadKind.SingleNode,
        Privileges = new ResolvedPrivileges { RunAsUser = WorkloadUser, FsGroup = VolumeGroup },
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        Volumes =
        [
            new ResolvedVolume
            {
                Id = "data",
                MountPath = mountPath,
                Size = "64Mi",
                Criticality = VolumeCriticality.Recoverable,
                ResourceName = _volumeName,
            },
        ],
        SpecHash = $"spechash-{_instanceId:N}",
    };

    private static async Task<bool> EnsureImageAsync(IDockerClient client, string image)
    {
        try
        {
            await client.Images.InspectImageAsync(image, CancellationToken.None);
            return true;
        }
        catch (DockerApiException)
        {
        }

        try
        {
            var parsed = DockerRegistryAuth.ParseReference(image);
            await client.Images.CreateImageAsync(
                new ImagesCreateParameters { FromImage = parsed.FromImage, Tag = parsed.Tag },
                authConfig: null,
                new Progress<JSONMessage>(),
                CancellationToken.None);
            await client.Images.InspectImageAsync(image, CancellationToken.None);
            return true;
        }
        catch (DockerApiException)
        {
            return false;
        }
    }

    private static async Task IgnoreMissingAsync(Func<Task> remove)
    {
        try
        {
            await remove();
        }
        catch (DockerApiException)
        {
        }
    }
}
