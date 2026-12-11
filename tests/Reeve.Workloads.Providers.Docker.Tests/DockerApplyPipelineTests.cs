using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerApplyPipelineTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string SpecHash = "abc123def456";
    private const string NetworkName = "reeve-workloads";

    private readonly IDockerDaemonGate _gate = Substitute.For<IDockerDaemonGate>();
    private readonly IDockerImagePuller _puller = Substitute.For<IDockerImagePuller>();
    private readonly IDockerNetworkManager _networks = Substitute.For<IDockerNetworkManager>();
    private readonly IDockerVolumeManager _volumes = Substitute.For<IDockerVolumeManager>();
    private readonly IDockerContainerManager _containers = Substitute.For<IDockerContainerManager>();
    private readonly IDockerJournaledRecreate _recreate = Substitute.For<IDockerJournaledRecreate>();
    private readonly IDockerRollbackCoordinator _rollback = Substitute.For<IDockerRollbackCoordinator>();
    private readonly CreateContainerParameters _desired = new() { Image = "desired" };

    public DockerApplyPipelineTests()
    {
        _gate.EvaluateAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PreflightCheck>>(Array.Empty<PreflightCheck>()));
        _puller.PullAsync(
                Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<IProgress<DockerPullProgress>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _networks.EnsureSharedNetworkAsync(
                Arg.Any<IDockerClient>(), Arg.Any<DockerProviderSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerNetworkEnsureResult.Ok(NetworkName)));
        _networks.RenderNetworking(Arg.Any<WorkloadDesiredSpec>(), Arg.Any<string>())
            .Returns(call => new DockerNetworkManager()
                .RenderNetworking(call.Arg<WorkloadDesiredSpec>(), call.ArgAt<string>(1)));
        _volumes.EnsureVolumesAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Ok()));
        _containers.FindContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<DockerContainerRef?>(null));
        _containers.BuildContainerParameters(Arg.Any<DockerContainerRenderContext>()).Returns(_desired);
    }

    [Fact]
    public async Task A_gate_check_that_fails_rejects_the_apply_before_anything_is_pulled()
    {
        _gate.EvaluateAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PreflightCheck>>(
                [PreflightCheck.Fail("daemon-arch", PreflightSeverity.Error, "the daemon is armv7")]));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.Rejected);
        result.Message.Should().Contain("the daemon is armv7");
        await _puller.DidNotReceiveWithAnyArgs().PullAsync(default!, default!, default!, default, default);
    }

    [Theory]
    [InlineData("Unreachable", WorkloadApplyReason.ProviderUnreachable)]
    [InlineData("Rejected", WorkloadApplyReason.Rejected)]
    [InlineData("Error", WorkloadApplyReason.Error)]
    public async Task A_failed_pull_maps_its_failure_kind_and_stops_before_the_network(
        string kindName, WorkloadApplyReason reason)
    {
        _puller.PullAsync(
                Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<IProgress<DockerPullProgress>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Fail(Enum.Parse<DockerFailureKind>(kindName), "pull refused")));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(reason);
        result.Message.Should().Be("pull refused");
        await _networks.DidNotReceiveWithAnyArgs().EnsureSharedNetworkAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_shared_network_that_cannot_be_ensured_fails_the_apply_with_its_message_and_stops_before_the_volumes()
    {
        _networks.EnsureSharedNetworkAsync(
                Arg.Any<IDockerClient>(), Arg.Any<DockerProviderSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerNetworkEnsureResult.Fail(DockerFailureKind.Unreachable, "no daemon")));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.ProviderUnreachable);
        result.Message.Should().Be("no daemon");
        await _volumes.DidNotReceiveWithAnyArgs().EnsureVolumesAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task A_shared_network_without_a_name_fails_the_apply_with_the_default_message()
    {
        _networks.EnsureSharedNetworkAsync(
                Arg.Any<IDockerClient>(), Arg.Any<DockerProviderSettings>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DockerNetworkEnsureResult { Succeeded = true, NetworkName = " " }));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("could not ensure the shared docker network");
    }

    [Fact]
    public async Task A_volume_failure_fails_the_apply_with_its_message_and_creates_no_container()
    {
        _volumes.EnsureVolumesAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerOperationResult.Fail(DockerFailureKind.Rejected, "volume refused")));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.Rejected);
        result.Message.Should().Be("volume refused");
        await _containers.DidNotReceiveWithAnyArgs().CreateAndStartAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_workload_with_no_container_yet_is_created_and_reported_applied_with_its_spec_hash()
    {
        _containers.CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerContainerMutationResult.Ok(new DockerContainerRef { Id = "c1", Name = "c1" })));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Succeeded.Should().BeTrue();
        result.AppliedSpecHash.Should().Be(SpecHash);
        await _recreate.DidNotReceiveWithAnyArgs().RecreateAsync(default!, default!, default!, default!, default!, default);
    }

    [Fact]
    public async Task A_create_that_fails_after_the_container_exists_rolls_it_back_and_reports_the_rollback()
    {
        var candidate = new DockerContainerRef { Id = "candidate", Name = "candidate" };
        _containers.CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerContainerMutationResult.Fail(DockerFailureKind.Unreachable, "start failed", candidate)));
        _rollback.RollbackAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), candidate, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new DockerRollbackResult { PreviousRestored = false, Message = "the candidate was removed." }));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.ProviderUnreachable);
        result.Message.Should().Be("start failed; the candidate was removed.");
    }

    [Fact]
    public async Task A_create_whose_rollback_throws_still_reports_the_original_failure()
    {
        var candidate = new DockerContainerRef { Id = "candidate", Name = "candidate" };
        _containers.CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerContainerMutationResult.Fail(DockerFailureKind.Rejected, "start failed", candidate)));
        _rollback.RollbackAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), Arg.Any<DockerContainerRef>(),
                Arg.Any<DockerContainerRef?>(), Arg.Any<CancellationToken>())
            .Returns<Task<DockerRollbackResult>>(_ => throw new InvalidOperationException("daemon gone"));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.Rejected);
        result.Message.Should().Be("start failed");
    }

    [Fact]
    public async Task A_create_that_fails_before_any_container_exists_reports_the_failure_without_a_rollback()
    {
        _containers.CreateAndStartAsync(Arg.Any<IDockerClient>(), _desired, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(DockerContainerMutationResult.Fail(DockerFailureKind.Error, "create refused")));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Reason.Should().Be(WorkloadApplyReason.Error);
        result.Message.Should().Be("create refused");
        await _rollback.DidNotReceiveWithAnyArgs().RollbackAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task A_workload_with_a_container_is_handed_to_the_journaled_recreate()
    {
        var current = new DockerContainerRef { Id = "current", Name = "current" };
        _containers.FindContainerAsync(Arg.Any<IDockerClient>(), Arg.Any<WorkloadRef>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<DockerContainerRef?>(current));
        _containers.ReadHeldEnvAsync(
                Arg.Any<IDockerClient>(), current, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()));
        var recreated = WorkloadApplyResult.Applied(SpecHash);
        _recreate.RecreateAsync(
                Arg.Any<IDockerClient>(), Arg.Any<WorkloadDesiredSpec>(), current, _desired, _rollback, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(recreated));

        var result = await BuildProvider().ApplyAsync(Spec(), progress: null);

        result.Should().BeSameAs(recreated);
        await _containers.DidNotReceiveWithAnyArgs().CreateAndStartAsync(default!, default!, default);
    }

    [Fact]
    public async Task A_pull_reports_its_progress_to_the_caller_as_apply_progress()
    {
        _puller.PullAsync(
                Arg.Any<IDockerClient>(), Arg.Any<string>(), Arg.Any<DockerProviderSettings>(),
                Arg.Any<IProgress<DockerPullProgress>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                call.Arg<IProgress<DockerPullProgress>>().Report(new DockerPullProgress { Percent = 40, Message = "layer 1" });
                return Task.FromResult(DockerOperationResult.Fail(DockerFailureKind.Error, "stop here"));
            });
        var reported = new List<WorkloadApplyProgress>();

        await BuildProvider().ApplyAsync(Spec(), new CollectingProgress(reported));

        reported.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Percent = 40, Message = "layer 1" });
    }

    private sealed class CollectingProgress(List<WorkloadApplyProgress> reported) : IProgress<WorkloadApplyProgress>
    {
        public void Report(WorkloadApplyProgress value) => reported.Add(value);
    }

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
        clientFactory.CreateClient(Arg.Any<string>()).Returns(Substitute.For<IDockerClient>());

        var validator = Substitute.For<IDockerDeploymentValidator>();
        validator.Validate(Arg.Any<WorkloadDesiredSpec>()).Returns(Array.Empty<PreflightCheck>());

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
            validator,
            _gate,
            _recreate,
            Substitute.For<IDockerLogReader>(),
            _rollback,
            Substitute.For<IDockerStatusMapper>(),
            scopeFactory,
            NullLogger<DockerWorkloadProvider>.Instance);
    }

    private static WorkloadDesiredSpec Spec() => new()
    {
        GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        InstanceId = InstanceId,
        Inst8 = "11111111",
        Provider = DockerProvider.Id,
        ResourceName = "wl-matter",
        SecretName = "wl-matter-secret",
        Labels = DefaultWorkloadResourceNamer.Instance.Labels(new WorkloadLabelSubject
        {
            InstanceId = InstanceId,
            InstallationId = "install-1",
            SpecHash = SpecHash,
        }),
        Image = "ghcr.io/reeve/matter@sha256:1111111111111111111111111111111111111111111111111111111111111111",
        Kind = WorkloadKind.SingleNode,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = SpecHash,
    };
}
