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

    [Fact]
    public void A_recovered_pods_old_attachment_failure_does_not_fail_a_rollout_in_progress()
    {
        var raw = KubernetesWorkloadProjection.Build(
            Deployment(generation: 5, observedGeneration: 4, replicas: 1, updated: 1, ready: 1),
            null, RunningPods(1), SandboxFailureOn("res-0"), jobs: [], podsRead: true, existingClaims: null);

        var status = KubernetesStatusMapper.Map(raw);

        status.Phase.Should().Be(WorkloadProviderPhase.Running);
        status.Message.Should().Be("Rolling out the current revision: 1/1 updated, 1/1 ready.");
        KubernetesStatusMapper.TryReadAttachmentMissing(status).Should().BeNull();
    }

    [Fact]
    public void A_pending_pod_blocked_on_its_attachment_is_reported_as_the_named_attachment_failure()
    {
        var pods = new V1PodList
        {
            Items =
            [
                new V1Pod { Metadata = new V1ObjectMeta { Name = "res-1" }, Status = new V1PodStatus { Phase = "Pending" } },
            ],
        };
        var raw = KubernetesWorkloadProjection.Build(
            Deployment(generation: 5, observedGeneration: 5, replicas: 1, updated: 1, ready: 0),
            null, pods, SandboxFailureOn("res-1"), jobs: [], podsRead: true, existingClaims: null);

        var status = KubernetesStatusMapper.Map(raw);

        status.Phase.Should().Be(WorkloadProviderPhase.Failed);
        KubernetesStatusMapper.TryReadAttachmentMissing(status)!.NetworkName.Should().Be("vlan100-dhcp");
    }

    [Fact]
    public void A_rolled_out_deployment_with_some_replicas_ready_serves_and_says_how_many()
    {
        var status = KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            Deployment(generation: 2, observedGeneration: 2, replicas: 3, updated: 3, ready: 2, desired: 3),
            null, PodsWithOneCrashing(3), events: null, jobs: [], podsRead: true, existingClaims: null));

        status.Phase.Should().Be(WorkloadProviderPhase.Ready);
        status.ProviderReady.Should().BeTrue();
        (status.ReadyReplicas, status.DesiredReplicas).Should().Be((2, 3));
        status.Message.Should().StartWith("2 of 3 replicas ready.");
    }

    [Fact]
    public void A_per_node_daemonset_with_a_crashing_pod_beside_ready_ones_fails()
    {
        var status = KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            null, DaemonSet(generation: 2, observedGeneration: 2, desired: 3, updated: 3, ready: 2),
            PodsWithOneCrashing(3), events: null, jobs: [], podsRead: true, existingClaims: null));

        status.Phase.Should().Be(WorkloadProviderPhase.Failed);
        status.ProviderReady.Should().BeFalse();
        status.ReadyReplicas.Should().BeNull();
    }

    [Fact]
    public void A_deployment_with_no_replica_ready_and_a_crashing_pod_fails()
    {
        var status = KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            Deployment(generation: 2, observedGeneration: 2, replicas: 3, updated: 3, ready: 0, desired: 3),
            null, PodsWithOneCrashing(3), events: null, jobs: [], podsRead: true, existingClaims: null));

        status.Phase.Should().Be(WorkloadProviderPhase.Failed);
        status.ProviderReady.Should().BeFalse();
    }

    [Fact]
    public void A_rolling_update_with_old_replicas_still_serving_is_not_reported_as_partly_ready()
    {
        var status = KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            Deployment(generation: 3, observedGeneration: 3, replicas: 4, updated: 1, ready: 3, desired: 3),
            null, RunningPods(4), events: null, jobs: [], podsRead: true, existingClaims: null));

        status.ProviderReady.Should().BeFalse();
        status.ReadyReplicas.Should().BeNull();
        status.Message.Should().StartWith("Rolling out the current revision");
    }

    private static V1PodList PodsWithOneCrashing(int count)
    {
        var pods = RunningPods(count);
        pods.Items[0].Status.ContainerStatuses =
        [
            new V1ContainerStatus
            {
                Name = "app",
                Image = "img",
                ImageID = "img",
                Ready = false,
                RestartCount = 4,
                State = new V1ContainerState { Waiting = new V1ContainerStateWaiting { Reason = "CrashLoopBackOff" } },
            },
        ];
        return pods;
    }

    private static Corev1EventList SandboxFailureOn(string podName) => new()
    {
        Items =
        [
            new Corev1Event
            {
                InvolvedObject = new V1ObjectReference { Kind = "Pod", Name = podName },
                Metadata = new V1ObjectMeta { Name = podName + ".sandbox" },
                Reason = "FailedCreatePodSandBox",
                Type = "Warning",
                LastTimestamp = new DateTime(2026, 7, 29, 10, 0, 0, DateTimeKind.Utc),
                Message = "Failed to create pod sandbox: rpc error: code = Unknown desc = [reeve/" + podName + "/8c0b]: error adding "
                    + "container to network: Multus: failed to get network attachment definition vlan100-dhcp: "
                    + "networkattachmentdefinitions.k8s.cni.cncf.io \"vlan100-dhcp\" not found",
            },
        ],
    };

    private static WorkloadStatus Map(V1Deployment deployment)
        => KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            deployment, null, RunningPods(1), events: null, jobs: [], podsRead: true, existingClaims: null));

    private static WorkloadStatus Map(V1DaemonSet daemonSet)
        => KubernetesStatusMapper.Map(KubernetesWorkloadProjection.Build(
            null, daemonSet, RunningPods(daemonSet.Status.DesiredNumberScheduled), events: null, jobs: [], podsRead: true, existingClaims: null));

    private static V1Deployment Deployment(long? generation, long observedGeneration, int replicas, int updated, int ready, int desired = 1) => new()
    {
        Metadata = new V1ObjectMeta { Name = "res", Generation = generation },
        Spec = new V1DeploymentSpec { Replicas = desired },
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
