using System;
using System.Net;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Tests.Shared;
using Xunit;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesPodCreationRefusalTests
{
    private const string Copied = "pods \"zwave-old\" is forbidden: hostPath volumes";
    private const string Own = "pods \"zwave-new\" is forbidden: exceeded quota";
    private static readonly Guid Refused = RefusingCluster.Instance;
    private static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task A_refused_pod_is_Failed_with_the_reason_of_the_current_ReplicaSet()
    {
        var cluster = Cluster();
        cluster.AddReplicaSet("zwave:1", Copied);
        cluster.AddReplicaSet("zwave:2", Own);

        var status = await cluster.ReadStatusAsync();

        status.Phase.Should().Be(WorkloadProviderPhase.Failed);
        status.Message.Should().Be("Kubernetes refused to create the pod: " + Own);
    }

    [Fact]
    public async Task A_batched_read_reports_only_the_refused_instance_as_refused()
    {
        var cluster = WithARefusedAndARunningInstance();

        var statuses = await cluster.ReadStatusesAsync(Refused, Other);

        statuses[Refused].Message.Should().Be("Kubernetes refused to create the pod: " + Own);
        statuses[Other].Phase.Should().Be(WorkloadProviderPhase.Running);
        cluster.ReplicaSetLists.Should().Be(1);
    }

    [Fact]
    public async Task A_batched_read_with_a_forbidden_list_leaves_the_other_instance_alone()
    {
        var cluster = WithARefusedAndARunningInstance();
        cluster.ReplicaSetListStatus = HttpStatusCode.Forbidden;

        var statuses = await cluster.ReadStatusesAsync(Refused, Other);

        statuses[Refused].Phase.Should().Be(WorkloadProviderPhase.Pending);
        statuses[Refused].Message.Should().Contain("list on replicasets in apps").And.NotContain(Copied);
        statuses[Other].Phase.Should().Be(WorkloadProviderPhase.Running);
    }

    [Theory]
    [InlineData("zwave:1", null, "FailedCreate")]
    [InlineData("zwave:2", "another-uid", "FailedCreate")]
    [InlineData("zwave:2", null, "FailedDelete")]
    public async Task A_refusal_that_is_not_of_the_current_ReplicaSet_leaves_the_workload_Pending(
        string image, string? owner, string reason)
    {
        var cluster = Cluster();
        cluster.AddReplicaSet(image, Copied, owner: owner, reason: reason);

        var status = await cluster.ReadStatusAsync();

        status.Phase.Should().Be(WorkloadProviderPhase.Pending);
        status.Message.Should().Be("No pods scheduled yet.");
    }

    [Fact]
    public async Task A_current_ReplicaSet_without_a_failure_is_Pending_although_an_old_one_failed()
    {
        var cluster = Cluster();
        cluster.AddReplicaSet("zwave:1", Copied);
        cluster.AddReplicaSet("zwave:2", null);

        (await cluster.ReadStatusAsync()).Phase.Should().Be(WorkloadProviderPhase.Pending);
    }

    [Fact]
    public async Task A_forbidden_ReplicaSet_list_is_Pending_and_names_the_permission()
    {
        var cluster = Cluster();
        cluster.ReplicaSetListStatus = HttpStatusCode.Forbidden;

        var status = await cluster.ReadStatusAsync();

        status.Phase.Should().Be(WorkloadProviderPhase.Pending);
        status.Message.Should().Contain("list on replicasets in apps").And.NotContain(Copied);
    }

    [Theory]
    [InlineData("False", 2L, 1, false)]
    [InlineData("True", 1L, 1, false)]
    [InlineData("True", 2L, 0, false)]
    [InlineData("True", 2L, 1, true)]
    public async Task ReplicaSets_are_not_listed_without_a_current_refusal_and_no_pods(
        string conditionStatus, long observedGeneration, int replicas, bool oldPodRuns)
    {
        var cluster = Cluster();
        cluster.AddReplicaSet("zwave:2", Own);
        var deployment = cluster.Deployments[0];
        deployment.Spec.Replicas = replicas;
        deployment.Status.ObservedGeneration = observedGeneration;
        deployment.Status.Conditions[0].Status = conditionStatus;
        if (oldPodRuns)
        {
            cluster.StartPod();
        }

        var status = await cluster.ReadStatusAsync();

        status.Phase.Should().Be(oldPodRuns ? WorkloadProviderPhase.Running : WorkloadProviderPhase.Pending);
        cluster.ReplicaSetLists.Should().Be(0);
    }

    private static RefusingCluster Cluster()
    {
        var cluster = new RefusingCluster();
        cluster.Deploy("zwave:2", Copied);
        return cluster;
    }

    private static RefusingCluster WithARefusedAndARunningInstance()
    {
        var cluster = Cluster();
        cluster.AddReplicaSet("zwave:2", Own);
        cluster.Deploy("zwave:2", Copied, Other);
        cluster.AddReplicaSet("zwave:2", null, Other);
        cluster.StartPod(Other);
        return cluster;
    }
}
