using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using NSubstitute;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerDiskScratchTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly IDockerVolumeGroupOwnership _ownership = Substitute.For<IDockerVolumeGroupOwnership>();
    private readonly IDockerClient _client = Substitute.For<IDockerClient>();
    private readonly IContainerOperations _operations = Substitute.For<IContainerOperations>();

    public DockerDiskScratchTests()
    {
        _client.Containers.Returns(_operations);
        _operations.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateContainerResponse { ID = "workload-1" }));
        _ownership.MakeScratchWritableAsync(
                Arg.Any<IDockerClient>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
    }

    private static CreateContainerParameters Parameters(params Mount[] mounts) => new()
    {
        Image = "ghcr.io/reeve/matter@sha256:1111111111111111111111111111111111111111111111111111111111111111",
        Name = "reeve-matter",
        Labels = new Dictionary<string, string> { [DockerProviderConstants.InstanceLabelKey] = InstanceId.ToString("D") },
        HostConfig = new HostConfig { Mounts = mounts.ToList() },
    };

    private static Mount Scratch(string target) => new() { Type = "volume", Target = target };

    private static Mount Named(string source, string target) => new() { Type = "volume", Source = source, Target = target };

    [Fact]
    public async Task A_disk_scratch_directory_is_made_writable_after_the_container_is_created_and_before_it_starts()
    {
        var order = new List<string>();
        _ownership.MakeScratchWritableAsync(
                Arg.Any<IDockerClient>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                order.Add("writable");
                return Task.FromResult(DockerOperationResult.Ok());
            });
        _operations.StartContainerAsync("workload-1", Arg.Any<ContainerStartParameters>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                order.Add("start");
                return Task.FromResult(true);
            });

        var result = await new DockerContainerManager(_ownership).CreateAndStartAsync(
            _client, Parameters(Named("data", "/data"), Scratch("/cache"), Scratch("/tmp/work")), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        order.Should().Equal("writable", "start");
        await _ownership.Received(1).MakeScratchWritableAsync(
            _client,
            InstanceId,
            "workload-1",
            Arg.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { "/cache", "/tmp/work" })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_container_without_disk_scratch_runs_no_helper()
    {
        var result = await new DockerContainerManager(_ownership).CreateAndStartAsync(
            _client, Parameters(Named("data", "/data")), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        await _ownership.DidNotReceiveWithAnyArgs().MakeScratchWritableAsync(default!, default, default!, default!, default);
    }

    [Fact]
    public async Task A_scratch_directory_that_cannot_be_made_writable_removes_the_container_with_its_volumes_and_never_starts_it()
    {
        _ownership.MakeScratchWritableAsync(
                Arg.Any<IDockerClient>(), Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Fail(DockerFailureKind.Rejected, "chmod refused")));

        var result = await new DockerContainerManager(_ownership).CreateAndStartAsync(
            _client, Parameters(Scratch("/cache")), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("chmod refused");
        await _operations.DidNotReceiveWithAnyArgs().StartContainerAsync(default!, default!, default);
        await _operations.Received(1).RemoveContainerAsync(
            "workload-1",
            Arg.Is<ContainerRemoveParameters>(p => p.Force == true && p.RemoveVolumes == true),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_helper_borrows_the_volumes_of_the_container_and_holds_no_more_than_the_right_to_change_a_mode()
    {
        var helper = DockerVolumeGroupOwnership.BuildScratchHelper(
            DockerVolumeGroupOwnership.TrustedHelperImage, InstanceId, "workload-1", ["/cache", "/tmp/work"]);

        helper.Image.Should().Be(DockerVolumeGroupOwnership.TrustedHelperImage);
        helper.User.Should().Be("0");
        helper.Entrypoint!.TakeLast(2).Should().Equal("/cache", "/tmp/work");
        helper.HostConfig!.VolumesFrom.Should().Equal("workload-1");
        helper.HostConfig.Mounts.Should().BeNullOrEmpty();
        helper.HostConfig.NetworkMode.Should().Be("none");
        helper.HostConfig.ReadonlyRootfs.Should().BeTrue();
        helper.HostConfig.CapDrop.Should().Equal("ALL");
        helper.HostConfig.CapAdd.Should().Equal("FOWNER");
        helper.HostConfig.Privileged.Should().BeFalse();
        helper.Labels![DockerVolumeGroupOwnership.HelperInstanceLabelKey].Should().Be(InstanceId.ToString("D"));
    }

    [Fact]
    public async Task The_helper_is_removed_without_the_volumes_it_borrowed()
    {
        _operations.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateContainerResponse { ID = "helper-1" }));
        _operations.WaitContainerAsync("helper-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ContainerWaitResponse { StatusCode = 0 }));

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        await _operations.Received(1).RemoveContainerAsync(
            "helper-1",
            Arg.Is<ContainerRemoveParameters>(p => p.Force == true && p.RemoveVolumes != true),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_helper_that_exits_non_zero_fails_the_step()
    {
        _operations.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateContainerResponse { ID = "helper-1" }));
        _operations.WaitContainerAsync("helper-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ContainerWaitResponse { StatusCode = 127 }));

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("exit 127");
    }
}
