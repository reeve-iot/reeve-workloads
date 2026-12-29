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
        await IgnoreMissingAsync(() => client.Images.DeleteImageAsync(_image, new ImageDeleteParameters { Force = true }, CancellationToken.None));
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

    private async Task<IDockerClient> PrepareImageAsync(string script)
    {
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

            var separator = _image.LastIndexOf(':');
            await client.Images.CommitContainerChangesAsync(
                new CommitContainerChangesParameters
                {
                    ContainerID = builder.ID,
                    RepositoryName = _image[..separator],
                    Tag = _image[(separator + 1)..],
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
