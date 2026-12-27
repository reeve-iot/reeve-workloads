using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Abstractions.Update;
using Reeve.Workloads.Core.Update;
using Reeve.Workloads.Tests.Shared;
using Xunit;
using static Reeve.Workloads.Core.Tests.Update.WorkloadUpdatePlanBuilder;

namespace Reeve.Workloads.Core.Tests.Update;

public sealed class WorkloadUpdateCreationRefusalTests
{
    private const string EarlierRefusal = "pods \"zwave-old\" is forbidden: hostPath volumes";
    private const string OwnRefusal = "pods \"zwave-new\" is forbidden: exceeded quota";

    [Fact]
    public async Task An_update_away_from_a_refused_version_is_not_rolled_back_by_the_old_refusal()
    {
        var update = await StartAsync();
        var cluster = new RefusingCluster();
        cluster.Deploy("zwave:2", EarlierRefusal);
        cluster.AddReplicaSet("zwave:1", EarlierRefusal);

        var first = await update.AdvanceAsync(cluster);

        first.Phase.Should().Be(WorkloadUpdatePhase.HealthGate);

        cluster.AddReplicaSet("zwave:2", refusal: null);
        cluster.Accept();
        var passed = await update.AdvanceAsync(cluster);
        var done = await update.Orchestrator.WalkAsync(update.Intent);

        passed.Phase.Should().Be(WorkloadUpdatePhase.SwappingModule);
        done.Phase.Should().Be(WorkloadUpdatePhase.Completed);
    }

    [Fact]
    public async Task A_refusal_that_clears_before_the_gate_timeout_does_not_roll_the_update_back()
    {
        var update = await StartAsync();
        var cluster = Refusing();

        var refused = await update.AdvanceAsync(cluster);
        update.Harness.Clock.Advance(update.Harness.Options.HealthGateTimeout - TimeSpan.FromSeconds(1));
        cluster.Accept();
        var passed = await update.AdvanceAsync(cluster);
        var done = await update.Orchestrator.WalkAsync(update.Intent);

        refused.Phase.Should().Be(WorkloadUpdatePhase.HealthGate);
        passed.Phase.Should().Be(WorkloadUpdatePhase.SwappingModule);
        done.Phase.Should().Be(WorkloadUpdatePhase.Completed);
    }

    [Fact]
    public async Task A_refusal_that_lasts_past_the_gate_timeout_fails_the_update_with_the_reason()
    {
        var update = await StartAsync();
        var cluster = Refusing();

        var refused = await update.AdvanceAsync(cluster);
        update.Harness.Clock.Advance(update.Harness.Options.HealthGateTimeout + TimeSpan.FromSeconds(1));
        var expired = await update.AdvanceAsync(cluster);

        refused.Phase.Should().Be(WorkloadUpdatePhase.HealthGate);
        expired.Phase.Should().Be(WorkloadUpdatePhase.RollingBack);
        update.Intent.Steps.Single().Message.Should()
            .Contain("Timeout")
            .And.Contain("Kubernetes refused to create the pod: " + OwnRefusal);
    }

    private static RefusingCluster Refusing()
    {
        var cluster = new RefusingCluster();
        cluster.Deploy("zwave:2", EarlierRefusal);
        cluster.AddReplicaSet("zwave:2", OwnRefusal);
        return cluster;
    }

    private sealed record Update(OrchestratorHarness Harness, WorkloadUpdateOrchestrator Orchestrator, WorkloadUpdateIntent Intent)
    {
        public async Task<WorkloadUpdateAdvanceResult> AdvanceAsync(RefusingCluster cluster)
        {
            Harness.Provider.StatusByWorkload["gateway"] = await cluster.ReadStatusAsync();
            return await Orchestrator.AdvanceAsync(Intent);
        }
    }

    private static async Task<Update> StartAsync()
    {
        var item = Item("gateway", InstanceGuid, "sha-new", "sha-old") with
        {
            Certification = WorkloadHealthGateCertification.ProviderReady,
            PreviousCertification = WorkloadHealthGateCertification.ProviderReady,
        };
        var plan = Plan(InstanceGuid, [item]);
        var harness = new OrchestratorHarness(plan);
        var gate = new WorkloadUpdateHealthGateAdapter([], harness.Registry, harness.Clock);
        var orchestrator = harness.OrchestratorWith(gate, harness.Clock, harness.Options);
        var intent = await harness.StageManualAsync(plan);
        await orchestrator.AdvanceAsync(intent);
        await orchestrator.AdvanceAsync(intent);
        var redeploy = await orchestrator.AdvanceAsync(intent);
        redeploy.Phase.Should().Be(WorkloadUpdatePhase.HealthGate);
        return new Update(harness, orchestrator, intent);
    }
}
