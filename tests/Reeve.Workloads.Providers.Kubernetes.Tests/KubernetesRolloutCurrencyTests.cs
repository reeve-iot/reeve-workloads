using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Providers.Kubernetes;
using Reeve.Workloads.Providers.Kubernetes.Objects;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesRolloutCurrencyTests
{
    [Fact]
    public void A_deployment_whose_controller_observed_the_current_generation_and_replaced_every_pod_is_ready()
    {
        var status = Map(Deployment(generation: 4, observedGeneration: 4, replicas: 1, updated: 1, ready: 1));

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ProviderReady.Should().BeTrue();
    }

    [Fact]
    public void A_deployment_whose_controller_has_not_observed_the_applied_generation_is_not_ready_on_the_old_pods_readiness()
    {
        var status = Map(Deployment(generation: 5, observedGeneration: 4, replicas: 1, updated: 1, ready: 1));

        status.ProviderReady.Should().BeFalse();
        status.Phase.Should().Be(WorkloadProviderPhase.Running);
        status.Message.Should().Be("Rolling out the current revision: 1/1 updated, 1/1 ready.");
    }

    [Fact]
    public void A_deployment_still_running_an_old_pod_beside_the_new_one_is_not_ready()
    {
        var status = Map(Deployment(generation: 5, observedGeneration: 5, replicas: 2, updated: 1, ready: 1));

        status.ProviderReady.Should().BeFalse();
        status.Message.Should().StartWith("Rolling out the current revision");
    }

    [Fact]
    public void A_deployment_with_no_updated_pod_yet_is_not_ready()
    {
        var status = Map(Deployment(generation: 5, observedGeneration: 5, replicas: 1, updated: 0, ready: 1));

        status.ProviderReady.Should().BeFalse();
        status.Message.Should().Be("Rolling out the current revision: 0/1 updated, 1/1 ready.");
    }

    [Fact]
    public void A_deployment_without_a_generation_is_not_taken_as_rolled_out()
        => Map(Deployment(generation: null, observedGeneration: 4, replicas: 1, updated: 1, ready: 1))
            .ProviderReady.Should().BeFalse();

    [Fact]
    public void A_daemonset_rolled_out_to_every_scheduled_node_is_ready()
    {
        var status = Map(DaemonSet(generation: 2, observedGeneration: 2, desired: 3, updated: 3, ready: 3));

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ProviderReady.Should().BeTrue();
    }

    [Fact]
    public void A_partly_updated_daemonset_is_not_ready_even_when_every_node_reports_a_ready_pod()
    {
        var status = Map(DaemonSet(generation: 3, observedGeneration: 3, desired: 3, updated: 1, ready: 3));

        status.ProviderReady.Should().BeFalse();
        status.Message.Should().Be("Rolling out the current revision: 1/3 updated, 3/3 ready.");
    }

    [Fact]
    public void A_daemonset_whose_controller_has_not_observed_the_applied_generation_is_not_ready()
        => Map(DaemonSet(generation: 4, observedGeneration: 3, desired: 3, updated: 3, ready: 3))
            .ProviderReady.Should().BeFalse();

    [Fact]
    public void An_unread_pod_list_does_not_turn_a_stale_rollout_ready()
    {
        var raw = KubernetesWorkloadProjection.Build(
            Deployment(generation: 5, observedGeneration: 4, replicas: 1, updated: 1, ready: 1),
            null, pods: null, events: null, jobs: [], podsRead: false, existingClaims: null);

        var status = KubernetesStatusMapper.Map(raw);

        status.ProviderReady.Should().BeFalse();
        status.Phase.Should().Be(WorkloadProviderPhase.Unknown);
    }

    private static WorkloadStatus Map(V1Deployment deployment)
        => KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            deployment, null, RunningPods(1), events: null, jobs: [], podsRead: true, existingClaims: null));

    private static WorkloadStatus Map(V1DaemonSet daemonSet)
        => KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            null, daemonSet, RunningPods(daemonSet.Status.DesiredNumberScheduled), events: null, jobs: [], podsRead: true, existingClaims: null));

    private static V1Deployment Deployment(long? generation, long observedGeneration, int replicas, int updated, int ready) => new()
    {
        Metadata = new V1ObjectMeta { Name = "res", Generation = generation },
        Spec = new V1DeploymentSpec { Replicas = 1 },
        Status = new V1DeploymentStatus
        {
            ObservedGeneration = observedGeneration,
            Replicas = replicas,
            UpdatedReplicas = updated,
            ReadyReplicas = ready,
        },
    };

    private static V1DaemonSet DaemonSet(long generation, long observedGeneration, int desired, int updated, int ready) => new()
    {
        Metadata = new V1ObjectMeta { Name = "res", Generation = generation },
        Status = new V1DaemonSetStatus
        {
            ObservedGeneration = observedGeneration,
            DesiredNumberScheduled = desired,
            CurrentNumberScheduled = desired,
            UpdatedNumberScheduled = updated,
            NumberReady = ready,
            NumberMisscheduled = 0,
        },
    };

    private static V1PodList RunningPods(int count) => new()
    {
        Items = Enumerable.Range(0, count)
            .Select(i => new V1Pod
            {
                Metadata = new V1ObjectMeta { Name = $"res-{i}" },
                Status = new V1PodStatus { Phase = "Running" },
            })
            .ToList(),
    };
}
