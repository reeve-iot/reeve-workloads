using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using NSubstitute;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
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

    private static WorkloadDesiredSpec FsGroupSpec() => new()
    {
        GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        InstanceId = InstanceId,
        Inst8 = "11111111",
        Provider = DockerProvider.Id,
        ResourceName = "reeve-wl-com-reeve-matter-matter-11111111",
        SecretName = "reeve-wl-com-reeve-matter-matter-11111111",
        Labels = new Dictionary<string, string>(),
        Image = "ghcr.io/reeve/matter@sha256:1111111111111111111111111111111111111111111111111111111111111111",
        Kind = WorkloadKind.SingleNode,
        Privileges = new ResolvedPrivileges { FsGroup = 1000 },
        Volumes =
        [
            new ResolvedVolume
            {
                Id = "data",
                MountPath = "/data",
                Size = "64Mi",
                Criticality = VolumeCriticality.Cache,
                ResourceName = "reeve-volume-data",
            },
        ],
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "abc123def456",
    };

    private static ContainerInspectResponse Inspected(string? user, params (string Name, string Destination)[] mounts) => new()
    {
        Config = new ContainerConfig { User = user },
        Mounts = mounts.Select(m => new MountPoint { Type = "volume", Name = m.Name, Destination = m.Destination }).ToList(),
    };

    private void Daemon(ContainerInspectResponse workload, long helperExit = 0)
    {
        _operations.InspectContainerAsync("workload-1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(workload));
        _operations.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateContainerResponse { ID = "helper-1" }));
        _operations.WaitContainerAsync("helper-1", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ContainerWaitResponse { StatusCode = helperExit }));
    }

    [Fact]
    public async Task The_helper_mounts_only_the_scratch_volumes_by_name_and_holds_no_more_than_the_right_to_change_a_mode()
    {
        Daemon(Inspected("1000", ("anon-cache", "/cache"), ("reeve-volume-data", "/data"), ("anon-work", "/tmp/work")));
        CreateContainerParameters? helper = null;
        _operations.CreateContainerAsync(Arg.Do<CreateContainerParameters>(p => helper = p), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateContainerResponse { ID = "helper-1" }));

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache", "/tmp/work"], CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        helper!.Image.Should().Be(DockerVolumeGroupOwnership.TrustedHelperImage);
        helper.User.Should().Be("0");
        helper.Entrypoint!.TakeLast(2).Should().Equal("/s/0", "/s/1");
        helper.HostConfig!.VolumesFrom.Should().BeNullOrEmpty();
        helper.HostConfig.Mounts!.Select(m => (m.Type, m.Source, m.Target)).Should().Equal(
            ("volume", "anon-cache", "/s/0"), ("volume", "anon-work", "/s/1"));
        helper.HostConfig.NetworkMode.Should().Be("none");
        helper.HostConfig.ReadonlyRootfs.Should().BeTrue();
        helper.HostConfig.CapDrop.Should().Equal("ALL");
        helper.HostConfig.CapAdd.Should().Equal("FOWNER");
        helper.HostConfig.Privileged.Should().BeFalse();
        helper.Labels![DockerVolumeGroupOwnership.HelperInstanceLabelKey].Should().Be(InstanceId.ToString("D"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("root:wheel")]
    [InlineData("1000:1000")]
    public async Task A_container_gets_the_helper_whatever_user_it_runs_as(string? user)
    {
        Daemon(Inspected(user, ("anon-cache", "/cache")));

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        await _operations.Received(1).CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_scratch_path_the_created_container_has_no_volume_for_fails_the_step()
    {
        Daemon(Inspected("1000", ("anon-cache", "/cache")));

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache", "/other"], CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.FailureKind.Should().Be(DockerFailureKind.Error);
        await _operations.DidNotReceiveWithAnyArgs().CreateContainerAsync(default!, default);
    }

    [Fact]
    public async Task The_helper_is_removed_without_the_volumes_it_mounted()
    {
        Daemon(Inspected("1000", ("anon-cache", "/cache")));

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
        Daemon(Inspected("1000", ("anon-cache", "/cache")), helperExit: 127);

        var result = await new DockerVolumeGroupOwnership()
            .MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("exit 127");
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_helper_image_that_cannot_be_pulled_is_a_refusal_naming_the_image_on_both_helper_paths(HttpStatusCode pullStatus)
    {
        Daemon(Inspected("1000", ("anon-cache", "/cache")));
        _client.Images.InspectImageAsync(DockerVolumeGroupOwnership.TrustedHelperImage, Arg.Any<CancellationToken>())
            .Returns<Task<ImageInspectResponse>>(_ => throw new DockerApiException(HttpStatusCode.NotFound, "no such image"));
        _client.Images.CreateImageAsync(
                Arg.Any<ImagesCreateParameters>(), Arg.Any<AuthConfig?>(), Arg.Any<IProgress<JSONMessage>>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new DockerApiException(pullStatus, "pull access denied"));
        var ownership = new DockerVolumeGroupOwnership();

        var scratch = await ownership.MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);
        var fsGroup = await ownership.EnsureAsync(_client, FsGroupSpec(), CancellationToken.None);

        foreach (var result in new[] { scratch, fsGroup })
        {
            result.Succeeded.Should().BeFalse();
            result.FailureKind.Should().Be(DockerFailureKind.Rejected);
            result.Message.Should().Contain(DockerVolumeGroupOwnership.TrustedHelperImage).And.Contain("docker load").And.Contain("pull");
        }

        await _operations.DidNotReceiveWithAnyArgs().CreateContainerAsync(default!, default);
    }

    [Fact]
    public async Task A_created_container_that_was_never_started_gets_its_scratch_made_writable_before_it_starts()
    {
        _operations.InspectContainerAsync("workload-1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(new ContainerInspectResponse
        {
            Config = new ContainerConfig { Labels = new Dictionary<string, string> { [DockerProviderConstants.InstanceLabelKey] = InstanceId.ToString("D") } },
            HostConfig = new HostConfig { Mounts = [Named("data", "/data"), Scratch("/cache")] },
        }));

        var result = await new DockerContainerManager(_ownership).EnsureScratchWritableAsync(_client, "workload-1", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        await _ownership.Received(1).MakeScratchWritableAsync(
            _client,
            InstanceId,
            "workload-1",
            Arg.Is<IReadOnlyList<string>>(paths => paths.SequenceEqual(new[] { "/cache" })),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_created_container_without_disk_scratch_needs_no_helper_when_it_is_started_later()
    {
        _operations.InspectContainerAsync("workload-1", Arg.Any<CancellationToken>()).Returns(Task.FromResult(new ContainerInspectResponse
        {
            HostConfig = new HostConfig { Mounts = [Named("data", "/data")] },
        }));

        var result = await new DockerContainerManager(_ownership).EnsureScratchWritableAsync(_client, "workload-1", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        await _ownership.DidNotReceiveWithAnyArgs().MakeScratchWritableAsync(default!, default, default!, default!, default);
    }

    private void MissingImage()
    {
        Daemon(Inspected("1000", ("anon-cache", "/cache")));
        _client.Images.InspectImageAsync(DockerVolumeGroupOwnership.TrustedHelperImage, Arg.Any<CancellationToken>())
            .Returns<Task<ImageInspectResponse>>(_ => throw new DockerApiException(HttpStatusCode.NotFound, "no such image"));
    }

    [Fact]
    public async Task An_error_in_the_pull_progress_stream_is_a_refusal_naming_the_image_on_both_helper_paths()
    {
        MissingImage();
        _client.Images.CreateImageAsync(
                Arg.Any<ImagesCreateParameters>(), Arg.Any<AuthConfig?>(), Arg.Any<IProgress<JSONMessage>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<IProgress<JSONMessage>>().Report(new JSONMessage { Error = new JSONError { Message = "pull access denied" } });
                return Task.CompletedTask;
            });
        var ownership = new DockerVolumeGroupOwnership();

        var scratch = await ownership.MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);
        var fsGroup = await ownership.EnsureAsync(_client, FsGroupSpec(), CancellationToken.None);

        foreach (var result in new[] { scratch, fsGroup })
        {
            result.Succeeded.Should().BeFalse();
            result.FailureKind.Should().Be(DockerFailureKind.Rejected);
            result.Message.Should().Contain(DockerVolumeGroupOwnership.TrustedHelperImage).And.Contain("pull access denied");
        }

        await _operations.DidNotReceiveWithAnyArgs().CreateContainerAsync(default!, default);
    }

    [Fact]
    public async Task A_connectivity_failure_during_the_pull_is_unreachable_not_rejected_on_both_helper_paths()
    {
        MissingImage();
        _client.Images.CreateImageAsync(
                Arg.Any<ImagesCreateParameters>(), Arg.Any<AuthConfig?>(), Arg.Any<IProgress<JSONMessage>>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new System.Net.Http.HttpRequestException("no such host"));
        var ownership = new DockerVolumeGroupOwnership();

        var scratch = await ownership.MakeScratchWritableAsync(_client, InstanceId, "workload-1", ["/cache"], CancellationToken.None);
        var fsGroup = await ownership.EnsureAsync(_client, FsGroupSpec(), CancellationToken.None);

        scratch.FailureKind.Should().Be(DockerFailureKind.Unreachable);
        fsGroup.FailureKind.Should().Be(DockerFailureKind.Unreachable);
        scratch.Message.Should().Contain(DockerVolumeGroupOwnership.TrustedHelperImage);
        fsGroup.Message.Should().Contain(DockerVolumeGroupOwnership.TrustedHelperImage);
    }
}
