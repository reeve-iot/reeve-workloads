using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerScanRunTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string HostName = "docker-host";

    private readonly IDockerDaemonGate _gate = Substitute.For<IDockerDaemonGate>();
    private readonly IDockerImagePuller _puller = Substitute.For<IDockerImagePuller>();
    private readonly IDockerNetworkManager _networks = Substitute.For<IDockerNetworkManager>();
    private readonly IDockerVolumeManager _volumes = Substitute.For<IDockerVolumeManager>();
    private readonly IDockerContainerManager _containers = Substitute.For<IDockerContainerManager>();
    private readonly CreateContainerParameters _desired = new() { Image = "desired" };
    private readonly IDockerClient _client = Substitute.For<IDockerClient>();
    private readonly IDockerStatusMapper _statusMapper = Substitute.For<IDockerStatusMapper>();

    public DockerScanRunTests()
    {
        _gate.EvaluateAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PreflightCheck>>(Array.Empty<PreflightCheck>()));
        _puller.PullAsync(
                Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<IProgress<DockerPullProgress>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _networks.EnsureSharedNetworkAsync(Arg.Any<IDockerClient>(), Arg.Any<DockerProviderSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerNetworkEnsureResult.Ok("reeve-workloads")));
        _networks.RenderNetworking(Arg.Any<WorkloadDesiredSpec>(), Arg.Any<string>())
            .Returns(call => new DockerNetworkManager().RenderNetworking(call.Arg<WorkloadDesiredSpec>(), call.ArgAt<string>(1)));
        _volumes.EnsureVolumesAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<DockerProviderSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>([]));
        _containers.BuildContainerParameters(Arg.Any<DockerContainerRenderContext>()).Returns(_desired);
        _containers.StopContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _containers.RemoveContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _containers.CreateAndStartAsync(Arg.Any<IDockerClient>(), Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerContainerMutationResult.Ok(new DockerContainerRef { Id = "run", Name = "run" })));
    }

    [Fact]
    public async Task A_scan_workload_without_a_pending_run_is_applied_and_creates_nothing()
    {
        var result = await BuildProvider().ApplyAsync(ScanSpec(runId: null), progress: null);

        result.Succeeded.Should().BeTrue();
        await _puller.DidNotReceiveWithAnyArgs().PullAsync(default!, default!, default!, default, default);
        await _containers.DidNotReceiveWithAnyArgs().CreateAndStartAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_scan_workload_without_a_pending_run_removes_the_containers_of_the_kind_it_replaced_and_keeps_the_last_run()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>(
            [
                new DockerContainerRef { Id = "service", Name = "wl-matter" },
                new DockerContainerRef { Id = "last-run", Name = "scan", ScanRun = WorkloadResourceNaming.ScanRunLabelValue("run-1") },
            ]));

        var result = await BuildProvider().ApplyAsync(ScanSpec(runId: null), progress: null);

        result.Succeeded.Should().BeTrue();
        await _containers.Received(1).StopContainerAsync(Arg.Any<IDockerClient>(), "service", Arg.Any<CancellationToken>());
        await _containers.Received(1).RemoveContainerAsync(Arg.Any<IDockerClient>(), "service", Arg.Any<CancellationToken>());
        await _containers.DidNotReceive().RemoveContainerAsync(Arg.Any<IDockerClient>(), "last-run", Arg.Any<CancellationToken>());
        await _volumes.DidNotReceiveWithAnyArgs().RemoveVolumesAsync(default!, default!, default);
        await _puller.DidNotReceiveWithAnyArgs().PullAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task A_scan_workload_without_a_pending_run_whose_old_container_cannot_be_removed_is_not_reported_applied()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>([new DockerContainerRef { Id = "service", Name = "wl-matter" }]));
        _containers.RemoveContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Fail(DockerFailureKind.Error, "removal in progress")));

        var result = await BuildProvider().ApplyAsync(ScanSpec(runId: null), progress: null);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("wl-matter").And.Contain("removal in progress");
    }

    [Fact]
    public async Task A_scan_workload_without_a_pending_run_on_an_unreachable_daemon_is_not_reported_applied()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("connection refused"));

        var result = await BuildProvider().ApplyAsync(ScanSpec(runId: null), progress: null);

        result.Succeeded.Should().BeFalse();
        result.Reason.Should().Be(WorkloadApplyReason.ProviderUnreachable);
    }

    [Fact]
    public async Task A_pending_run_starts_exactly_one_run_once_container()
    {
        var result = await BuildProvider().ApplyAsync(ScanSpec("run-1"), progress: null);

        result.Succeeded.Should().BeTrue();
        await _containers.Received(1).CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>());
        await _containers.DidNotReceiveWithAnyArgs().RemoveContainerAsync(default!, default!, default);
    }

    [Fact]
    public async Task The_container_of_a_finished_run_is_removed_when_the_next_run_starts()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>(
                [new DockerContainerRef { Id = "old", Name = "scan", ScanRun = WorkloadResourceNaming.ScanRunLabelValue("run-1") }]));

        var result = await BuildProvider().ApplyAsync(ScanSpec("run-2"), progress: null);

        result.Succeeded.Should().BeTrue();
        await _containers.Received(1).StopContainerAsync(Arg.Any<IDockerClient>(), "old", Arg.Any<CancellationToken>());
        await _containers.Received(1).RemoveContainerAsync(Arg.Any<IDockerClient>(), "old", Arg.Any<CancellationToken>());
        await _containers.Received(1).CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Applying_the_same_run_again_creates_and_removes_nothing()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>(
                [new DockerContainerRef { Id = "same", Name = "scan", ScanRun = WorkloadResourceNaming.ScanRunLabelValue("run-1") }]));

        var result = await BuildProvider().ApplyAsync(ScanSpec("run-1"), progress: null);

        result.Succeeded.Should().BeTrue();
        await _containers.DidNotReceiveWithAnyArgs().CreateAndStartAsync(default!, default!, default);
        await _containers.DidNotReceiveWithAnyArgs().RemoveContainerAsync(default!, default!, default);
        await _statusMapper.Received(1).KillOverdueScanAsync(_client, "same", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_earlier_run_container_that_cannot_be_removed_fails_the_apply_without_starting_a_run()
    {
        _containers.FindContainersAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DockerContainerRef>>(
                [new DockerContainerRef { Id = "old", Name = "scan", ScanRun = "run-1" }]));
        _containers.RemoveContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Fail(DockerFailureKind.Error, "removal in progress")));

        var result = await BuildProvider().ApplyAsync(ScanSpec("run-2"), progress: null);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("removal in progress");
        await _containers.DidNotReceiveWithAnyArgs().CreateAndStartAsync(default!, default!, default);
    }

    [Fact]
    public void The_run_container_never_restarts_and_carries_its_run_and_node()
    {
        var spec = ScanSpec("run-1");

        var parameters = new DockerContainerManager().BuildContainerParameters(new DockerContainerRenderContext
        {
            Spec = spec,
            ContainerName = "scan",
            SharedNetworkName = "reeve",
            Privilege = new DockerPrivilegeRenderer().RenderPrivileges(spec),
            Resource = new DockerResourceRenderer().RenderResources(spec),
            NetworkHostConfig = new HostConfig(),
        });

        parameters.HostConfig!.RestartPolicy.Name.Should().Be(RestartPolicyKind.No);
        parameters.Labels![DockerProviderConstants.ScanRunLabelKey].Should().Be(WorkloadResourceNaming.ScanRunLabelValue("run-1"));
        parameters.Labels[DockerProviderConstants.ScanNodeLabelKey].Should().Be(HostName);
    }

    [Fact]
    public async Task A_running_scan_container_is_not_terminal()
    {
        var status = await StatusOf(Inspected(running: true, exitCode: 0));

        status.Phase.Should().Be(WorkloadProviderPhase.Running);
        status.ScanRunTerminal.Should().BeFalse();
    }

    [Fact]
    public async Task A_scan_container_that_exited_cleanly_is_terminal_with_no_failed_nodes()
    {
        var status = await StatusOf(Inspected(running: false, exitCode: 0));

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ScanRunTerminal.Should().BeTrue();
        status.ScanFailedNodeNames.Should().BeEmpty();
    }

    [Fact]
    public async Task A_scan_container_that_exited_with_an_error_is_terminal_and_names_the_host_as_failed()
    {
        var status = await StatusOf(Inspected(running: false, exitCode: 2));

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ScanRunTerminal.Should().BeTrue();
        status.ScanFailedNodeNames.Should().Equal(HostName);
    }

    [Fact]
    public async Task A_scan_container_that_died_is_a_failed_run()
    {
        var inspected = Inspected(running: false, exitCode: 0);
        inspected.State.Status = "dead";
        inspected.State.Dead = true;

        var status = await StatusOf(inspected);

        status.ScanRunTerminal.Should().BeTrue();
        status.ScanFailedNodeNames.Should().Equal(HostName);
    }

    [Fact]
    public async Task A_scan_container_running_past_the_deadline_is_killed_and_the_run_fails()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var killed = Inspected(running: false, exitCode: 137);
        var operations = ScanOperations(running, killed);
        time.Advance(DockerProviderConstants.ScanRunDeadline - TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        var status = await StatusOf(operations, time);

        await operations.Received(1).KillContainerAsync("scan", Arg.Any<ContainerKillParameters>(), Arg.Any<CancellationToken>());
        status.ScanRunTerminal.Should().BeTrue();
        status.ScanFailedNodeNames.Should().Equal(HostName);
    }

    [Fact]
    public async Task A_scan_container_running_within_the_deadline_is_left_alone()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var operations = ScanOperations(running, running);
        time.Advance(DockerProviderConstants.ScanRunDeadline - TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        var status = await StatusOf(operations, time);

        await operations.DidNotReceiveWithAnyArgs().KillContainerAsync(default!, default!, default);
        status.ScanRunTerminal.Should().BeFalse();
        status.Phase.Should().Be(WorkloadProviderPhase.Running);
    }

    [Fact]
    public async Task Applying_the_run_again_kills_a_container_that_outlived_the_deadline_and_not_one_within_it()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var operations = ScanOperations(running, running);
        _client.Containers.Returns(operations);
        var mapper = new DockerStatusMapper(time);

        (await mapper.KillOverdueScanAsync(_client, "scan", CancellationToken.None)).Should().BeFalse();
        await operations.DidNotReceiveWithAnyArgs().KillContainerAsync(default!, default!, default);

        time.Advance(DockerProviderConstants.ScanRunDeadline);
        (await mapper.KillOverdueScanAsync(_client, "scan", CancellationToken.None)).Should().BeTrue();
        await operations.Received(1).KillContainerAsync("scan", Arg.Any<ContainerKillParameters>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_scan_container_that_ended_while_it_was_being_killed_is_read_again_and_not_unknown(HttpStatusCode killRefusal)
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var ended = Inspected(running: false, exitCode: 0);
        var operations = ScanOperations(running, ended);
        operations.KillContainerAsync("scan", Arg.Any<ContainerKillParameters>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new DockerApiException(killRefusal, "container is not running"));
        time.Advance(DockerProviderConstants.ScanRunDeadline);

        var status = await StatusOf(operations, time);

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ScanRunTerminal.Should().BeTrue();
        status.ScanFailedNodeNames.Should().BeEmpty();
    }

    [Fact]
    public async Task A_scan_container_removed_while_it_was_being_killed_reads_as_not_found()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var operations = ScanOperations(running, running);
        operations.InspectContainerAsync("scan", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(running), Task.FromException<ContainerInspectResponse>(new DockerApiException(HttpStatusCode.NotFound, "gone")));
        time.Advance(DockerProviderConstants.ScanRunDeadline);

        var status = await StatusOf(operations, time);

        status.Phase.Should().Be(WorkloadProviderPhase.NotFound);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Applying_the_run_again_does_not_fail_when_the_overdue_container_ended_before_the_kill(HttpStatusCode killRefusal)
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var running = Inspected(running: true, exitCode: 0);
        running.State.StartedAt = "2026-12-21T09:55:00Z";
        var operations = ScanOperations(running, running);
        operations.KillContainerAsync("scan", Arg.Any<ContainerKillParameters>(), Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new DockerApiException(killRefusal, "container is not running"));
        _client.Containers.Returns(operations);
        time.Advance(DockerProviderConstants.ScanRunDeadline);

        var killed = await new DockerStatusMapper(time).KillOverdueScanAsync(_client, "scan", CancellationToken.None);

        killed.Should().BeFalse();
    }

    [Fact]
    public async Task Applying_the_run_again_does_not_fail_when_the_container_is_already_gone()
    {
        var operations = Substitute.For<IContainerOperations>();
        operations.InspectContainerAsync("scan", Arg.Any<CancellationToken>())
            .Returns<Task<ContainerInspectResponse>>(_ => throw new DockerApiException(HttpStatusCode.NotFound, "gone"));
        _client.Containers.Returns(operations);

        var killed = await new DockerStatusMapper().KillOverdueScanAsync(_client, "scan", CancellationToken.None);

        killed.Should().BeFalse();
    }

    [Fact]
    public async Task A_scan_preflight_whose_host_name_is_unreadable_is_blocked()
    {
        var system = Substitute.For<ISystemOperations>();
        system.GetSystemInfoAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SystemInfoResponse { Name = "" }));
        _client.System.Returns(system);

        var empty = await BuildProvider().PreflightAsync(ScanSpec("run-1"));

        empty.HasBlockingError.Should().BeTrue();
        empty.ReadyNodeNames.Should().BeNull();
        empty.Checks.Should().Contain(check => check.Id == "scan-nodes-readable" && !check.Passed);

        system.GetSystemInfoAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new HttpRequestException("daemon gone"));

        var failed = await BuildProvider().PreflightAsync(ScanSpec("run-1"));

        failed.HasBlockingError.Should().BeTrue();
        failed.ReadyNodeNames.Should().BeNull();
    }

    [Fact]
    public async Task A_scan_preflight_offers_the_docker_host_as_the_one_node()
    {
        var system = Substitute.For<ISystemOperations>();
        system.GetSystemInfoAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SystemInfoResponse { Name = HostName }));
        _client.System.Returns(system);

        var result = await BuildProvider().PreflightAsync(ScanSpec("run-1"));

        result.ReadyNodeNames.Should().Equal(HostName);
    }

    [Fact]
    public async Task A_preflight_of_a_service_workload_offers_no_scan_nodes()
    {
        var system = Substitute.For<ISystemOperations>();
        system.GetSystemInfoAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new SystemInfoResponse { Name = HostName }));
        _client.System.Returns(system);

        var result = await BuildProvider().PreflightAsync(ScanSpec("run-1") with { Kind = WorkloadKind.Service });

        result.ReadyNodeNames.Should().BeNull();
    }

    [Fact]
    public async Task Removing_a_container_removes_its_anonymous_volumes()
    {
        var operations = Substitute.For<IContainerOperations>();
        _client.Containers.Returns(operations);

        var removed = await new DockerContainerManager().RemoveContainerAsync(_client, "c1", CancellationToken.None);

        removed.Succeeded.Should().BeTrue();
        await operations.Received(1).RemoveContainerAsync(
            "c1", Arg.Is<ContainerRemoveParameters>(p => p.Force == true && p.RemoveVolumes == true), Arg.Any<CancellationToken>());
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static IContainerOperations ScanOperations(ContainerInspectResponse first, ContainerInspectResponse then)
    {
        var operations = Substitute.For<IContainerOperations>();
        operations.ListContainersAsync(Arg.Any<ContainersListParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IList<ContainerListResponse>>(
            [
                new ContainerListResponse
                {
                    ID = "scan",
                    State = "running",
                    Created = DateTime.UtcNow,
                    Labels = new Dictionary<string, string> { [DockerResourceNamer.InstanceLabelKey] = InstanceId.ToString("D") },
                },
            ]));
        operations.InspectContainerAsync("scan", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(first), Task.FromResult(then));
        return operations;
    }

    private async Task<WorkloadStatus> StatusOf(IContainerOperations operations, TimeProvider time)
    {
        _client.Containers.Returns(operations);
        return await new DockerStatusMapper(time).GetStatusAsync(_client, Reference(), CancellationToken.None);
    }

    private async Task<WorkloadStatus> StatusOf(ContainerInspectResponse inspected)
    {
        var operations = Substitute.For<IContainerOperations>();
        operations.ListContainersAsync(Arg.Any<ContainersListParameters>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IList<ContainerListResponse>>(
            [
                new ContainerListResponse
                {
                    ID = "scan",
                    State = inspected.State!.Running ? "running" : "exited",
                    Created = DateTime.UtcNow,
                    Labels = new Dictionary<string, string> { [DockerResourceNamer.InstanceLabelKey] = InstanceId.ToString("D") },
                },
            ]));
        operations.InspectContainerAsync("scan", Arg.Any<CancellationToken>()).Returns(Task.FromResult(inspected));
        _client.Containers.Returns(operations);

        return await new DockerStatusMapper().GetStatusAsync(_client, Reference(), CancellationToken.None);
    }

    private static ContainerInspectResponse Inspected(bool running, long exitCode) => new()
    {
        Name = "/scan",
        State = new State { Running = running, Status = running ? "running" : "exited", ExitCode = exitCode },
        Config = new ContainerConfig
        {
            Labels = new Dictionary<string, string>
            {
                [DockerProviderConstants.ScanRunLabelKey] = "run-1",
                [DockerProviderConstants.ScanNodeLabelKey] = HostName,
            },
        },
    };

    private static WorkloadRef Reference() => new()
    {
        InstanceId = InstanceId,
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        Inst8 = "11111111",
        Provider = DockerProvider.Id,
    };

    private static WorkloadDesiredSpec ScanSpec(string? runId) => new()
    {
        GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        InstanceId = InstanceId,
        Inst8 = "11111111",
        Provider = DockerProvider.Id,
        ResourceName = "reeve-matter-11111111",
        SecretName = "reeve-matter-11111111-secret",
        Labels = new Dictionary<string, string>(),
        Image = "ghcr.io/reeve/matter@sha256:0000000000000000000000000000000000000000000000000000000000000000",
        Kind = WorkloadKind.ScanPerNode,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        PendingScanRunId = runId,
        ScanReadyNodeNames = [HostName],
        SpecHash = "scan-hash",
    };

    private DockerWorkloadProvider BuildProvider()
    {
        var settingsService = Substitute.For<IWorkloadOrchestratorSecretReader>();
        settingsService.GetDecryptedSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new WorkloadOrchestratorSettings()));

        var serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(typeof(IWorkloadOrchestratorSecretReader)).Returns(settingsService);
        var scope = Substitute.For<IServiceScope>();
        scope.ServiceProvider.Returns(serviceProvider);
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        scopeFactory.CreateScope().Returns(scope);

        var clientFactory = Substitute.For<IDockerClientFactory>();
        clientFactory.CreateClient(Arg.Any<string>()).Returns(_client);

        var privilege = Substitute.For<IDockerPrivilegeRenderer>();
        privilege.RenderPrivileges(Arg.Any<WorkloadDesiredSpec>())
            .Returns(new DockerPrivilegeRendering { HostConfig = new HostConfig() });

        return new DockerWorkloadProvider(
            clientFactory,
            _puller,
            _networks,
            _volumes,
            _containers,
            privilege,
            new DockerResourceRenderer(),
            new DockerDeploymentValidator(),
            _gate,
            Substitute.For<IDockerJournaledRecreate>(),
            Substitute.For<IDockerLogReader>(),
            Substitute.For<IDockerRollbackCoordinator>(),
            _statusMapper,
            scopeFactory,
            NullLogger<DockerWorkloadProvider>.Instance);
    }
}
