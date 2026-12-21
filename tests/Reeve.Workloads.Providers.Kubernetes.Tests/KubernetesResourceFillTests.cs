using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Abstractions.Contracts;
using Xunit;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesResourceFillTests
{
    private const long Mi = 1024L * 1024;
    private const long Gi = Mi * 1024;

    private static ClusterResourceQuota Quota(string name, params (FillResource Resource, long Hard, long Used)[] tracked)
        => new()
        {
            Name = name,
            Tracked = tracked.ToDictionary(entry => entry.Resource, entry => new QuotaTracking(entry.Hard, entry.Used)),
        };

    private static NamespaceResourceConstraints Constraints(
        IReadOnlyList<ClusterResourceQuota> quotas, params FillResource[] limitRangeDefaults)
        => new() { Quotas = quotas, LimitRangeDefaults = new HashSet<FillResource>(limitRangeDefaults) };

    private static ResourceFillDecision Decide(
        ResolvedResources? declared, int replicas, params ClusterResourceQuota[] quotas)
        => KubernetesResourceFill.Decide(declared, replicas, Constraints(quotas));

    private static WorkloadDesiredSpec ServiceSpec() => new()
    {
        GroupInstanceId = Guid.NewGuid(),
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        InstanceId = Guid.NewGuid(),
        Inst8 = "11111111",
        Provider = KubernetesProvider.Id,
        ResourceName = "reeve-matter",
        SecretName = "reeve-matter",
        Labels = new Dictionary<string, string>(),
        Image = "ghcr.io/reeve/matter@sha256:" + new string('a', 64),
        Kind = WorkloadKind.Service,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "hash",
    };

    [Fact]
    public void No_quota_fills_nothing_and_records_nothing()
    {
        var decision = Decide(null, 1);

        decision.Fills.Should().BeEmpty();
        decision.Degradation.Should().BeNull();
        decision.Refusal.Should().BeNull();
    }

    [Fact]
    public void A_quota_that_tracks_only_the_cpu_request_fills_only_that()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.RequestsCpu, 4000, 0)));

        decision.Fills.Should().BeEquivalentTo(new Dictionary<FillResource, long> { [FillResource.RequestsCpu] = 10 });
        var degradation = decision.Degradation!;
        degradation.Feature.Should().Be(WorkloadFeature.UnboundedResources);
        degradation.Reason.Should().Be(WorkloadDegradationReason.ResourceQuota);
        degradation.Message.Should().Contain("'q'").And.Contain("requests.cpu 10m");
    }

    [Fact]
    public void A_memory_request_is_filled_with_32Mi()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.RequestsMemory, Gi, 0)));

        decision.Fills[FillResource.RequestsMemory].Should().Be(32 * Mi);
    }

    [Fact]
    public void A_cpu_limit_is_filled_with_one_core_when_the_room_allows()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsCpu, 8000, 1000)));

        decision.Fills[FillResource.LimitsCpu].Should().Be(1000);
        decision.Degradation!.Message.Should().Contain("limits.cpu 1");
    }

    [Fact]
    public void A_memory_limit_with_three_Gi_of_room_is_one_Gi()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsMemory, 4 * Gi, Gi)));

        decision.Fills[FillResource.LimitsMemory].Should().Be(Gi);
        decision.Degradation!.Message.Should().Contain("limits.memory 1Gi");
    }

    [Fact]
    public void A_memory_limit_is_capped_at_the_room_that_is_left()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsMemory, Gi, 512 * Mi)));

        decision.Fills[FillResource.LimitsMemory].Should().Be(512 * Mi);
        decision.Degradation!.Message.Should().Contain("limits.memory 512Mi");
    }

    [Fact]
    public void The_room_is_shared_between_the_replicas_of_a_service()
    {
        var decision = Decide(null, 4, Quota("q", (FillResource.LimitsMemory, 2 * Gi, 0)));

        decision.Fills[FillResource.LimitsMemory].Should().Be(512 * Mi);
    }

    [Fact]
    public void A_limit_range_default_that_covers_the_tracked_resource_fills_nothing()
    {
        var decision = KubernetesResourceFill.Decide(
            null, 1, Constraints([Quota("q", (FillResource.LimitsMemory, 4 * Gi, 0))], FillResource.LimitsMemory));

        decision.Fills.Should().BeEmpty();
        decision.Degradation.Should().BeNull();
    }

    [Fact]
    public void A_limit_range_that_covers_one_of_two_resources_leaves_the_other_to_be_filled()
    {
        var decision = KubernetesResourceFill.Decide(
            null,
            1,
            Constraints(
                [Quota("q", (FillResource.RequestsCpu, 4000, 0), (FillResource.RequestsMemory, 4 * Gi, 0))],
                FillResource.RequestsCpu));

        decision.Fills.Keys.Should().BeEquivalentTo([FillResource.RequestsMemory]);
    }

    [Fact]
    public void A_value_the_workload_declares_is_not_filled()
    {
        var decision = Decide(
            new ResolvedResources { RequestsCpu = "250m", LimitsMemory = "256Mi" },
            1,
            Quota("q", (FillResource.RequestsCpu, 4000, 0), (FillResource.LimitsMemory, 4 * Gi, 0)));

        decision.Fills.Should().BeEmpty();
        decision.Degradation.Should().BeNull();
    }

    [Fact]
    public void A_declared_limit_stands_in_for_the_request_the_cluster_derives_from_it()
    {
        var decision = Decide(
            new ResolvedResources { LimitsCpu = "500m" }, 1, Quota("q", (FillResource.RequestsCpu, 4000, 0)));

        decision.Fills.Should().BeEmpty();
    }

    [Fact]
    public void The_short_quota_keys_count_as_requests()
    {
        var quotas = KubernetesClusterInspector.MapQuotas(new V1ResourceQuotaList
        {
            Items =
            [
                new V1ResourceQuota
                {
                    Metadata = new V1ObjectMeta { Name = "short" },
                    Status = new V1ResourceQuotaStatus
                    {
                        Hard = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("2"), ["memory"] = new("1Gi") },
                        Used = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("500m") },
                    },
                },
            ],
        });

        var decision = KubernetesResourceFill.Decide(null, 1, Constraints(quotas));

        decision.Fills.Keys.Should().BeEquivalentTo([FillResource.RequestsCpu, FillResource.RequestsMemory]);
        quotas[0].Tracked[FillResource.RequestsCpu].Should().Be(new QuotaTracking(2000, 500));
        quotas[0].Tracked[FillResource.RequestsMemory].Should().Be(new QuotaTracking(Gi, 0));
    }

    [Fact]
    public void With_two_quotas_the_smaller_room_wins()
    {
        var decision = Decide(
            null,
            1,
            Quota("wide", (FillResource.LimitsMemory, 8 * Gi, 0)),
            Quota("narrow", (FillResource.LimitsMemory, Gi, 768 * Mi)));

        decision.Fills[FillResource.LimitsMemory].Should().Be(256 * Mi);
        decision.Degradation!.Message.Should().Contain("'narrow'").And.Contain("'wide'");
    }

    [Fact]
    public void A_room_below_the_request_is_a_refusal_naming_the_quota_and_the_room()
    {
        var decision = Decide(null, 1, Quota("tight", (FillResource.RequestsCpu, 100, 95)));

        decision.Refusal.Should().Contain("'tight'").And.Contain("requests.cpu").And.Contain("5m").And.Contain("Raise the quota");
        decision.Fills.Should().BeEmpty();
        decision.Degradation.Should().BeNull();
    }

    [Fact]
    public void A_quota_with_no_room_for_a_limit_is_a_refusal()
    {
        var decision = Decide(null, 1, Quota("full", (FillResource.LimitsMemory, Gi, Gi)));

        decision.Refusal.Should().Contain("'full'").And.Contain("limits.memory");
    }

    [Fact]
    public void A_filled_limit_is_never_below_the_workloads_own_request()
    {
        var decision = Decide(
            new ResolvedResources { RequestsMemory = "768Mi" }, 1, Quota("q", (FillResource.LimitsMemory, Gi, 0)));

        decision.Fills[FillResource.LimitsMemory].Should().Be(Gi);

        var squeezed = Decide(
            new ResolvedResources { RequestsMemory = "768Mi" }, 1, Quota("q", (FillResource.LimitsMemory, 2 * Gi, 1536 * Mi)));

        squeezed.Refusal.Should().NotBeNull();
    }

    [Fact]
    public void A_limit_follows_the_request_that_was_filled_for_it()
    {
        var decision = Decide(
            null,
            1,
            Quota("q", (FillResource.RequestsCpu, 4000, 0), (FillResource.LimitsCpu, 4000, 3995)));

        decision.Refusal.Should().NotBeNull();
    }

    [Fact]
    public void Apply_fills_only_the_containers_that_lack_the_value()
    {
        var rendered = new RenderedKubernetesObjects
        {
            Secret = new V1Secret(),
            Deployment = new V1Deployment
            {
                Spec = new V1DeploymentSpec
                {
                    Template = new V1PodTemplateSpec
                    {
                        Spec = new V1PodSpec
                        {
                            Containers =
                            [
                                new V1Container
                                {
                                    Name = "a",
                                    Resources = new V1ResourceRequirements
                                    {
                                        Requests = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("250m") },
                                    },
                                },
                                new V1Container { Name = "b" },
                            ],
                            InitContainers = [new V1Container { Name = "init" }],
                        },
                    },
                },
            },
        };
        var decision = Decide(null, 1, Quota("q", (FillResource.RequestsCpu, 4000, 0), (FillResource.LimitsMemory, 4 * Gi, 0)));

        KubernetesResourceFill.Apply(rendered, decision);

        var spec = rendered.Deployment!.Spec!.Template.Spec;
        spec.Containers[0].Resources.Requests["cpu"].ToString().Should().Be("250m");
        spec.Containers[0].Resources.Limits["memory"].ToString().Should().Be("1Gi");
        spec.Containers[1].Resources.Requests["cpu"].ToString().Should().Be("10m");
        spec.InitContainers[0].Resources.Requests["cpu"].ToString().Should().Be("10m");
        spec.InitContainers[0].Resources.Limits["memory"].ToString().Should().Be("1Gi");
    }

    [Fact]
    public void Container_limit_range_defaults_cover_limits_and_requests_but_other_types_do_not()
    {
        var covered = KubernetesClusterInspector.MapLimitRangeDefaults(new V1LimitRangeList
        {
            Items =
            [
                new V1LimitRange
                {
                    Spec = new V1LimitRangeSpec
                    {
                        Limits =
                        [
                            new V1LimitRangeItem
                            {
                                Type = "Container",
                                DefaultProperty = new Dictionary<string, ResourceQuantity> { ["memory"] = new("1Gi") },
                                DefaultRequest = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("100m") },
                            },
                            new V1LimitRangeItem
                            {
                                Type = "Pod",
                                DefaultProperty = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("1") },
                            },
                        ],
                    },
                },
            ],
        });

        covered.Should().BeEquivalentTo([FillResource.LimitsMemory, FillResource.RequestsMemory, FillResource.RequestsCpu]);
    }

    [Fact]
    public void A_limit_range_default_without_a_default_request_covers_the_request_and_one_with_it_covers_only_what_it_names()
    {
        var covered = KubernetesClusterInspector.MapLimitRangeDefaults(new V1LimitRangeList
        {
            Items =
            [
                new V1LimitRange
                {
                    Spec = new V1LimitRangeSpec
                    {
                        Limits =
                        [
                            new V1LimitRangeItem
                            {
                                Type = "Container",
                                DefaultProperty = new Dictionary<string, ResourceQuantity>
                                {
                                    ["cpu"] = new("1"),
                                    ["memory"] = new("1Gi"),
                                },
                                DefaultRequest = new Dictionary<string, ResourceQuantity> { ["cpu"] = new("100m") },
                            },
                        ],
                    },
                },
            ],
        });

        covered.Should().BeEquivalentTo(
            [FillResource.LimitsCpu, FillResource.LimitsMemory, FillResource.RequestsCpu, FillResource.RequestsMemory]);
    }

    [Fact]
    public void A_limit_range_default_alone_covers_a_quota_on_requests()
    {
        var covered = KubernetesClusterInspector.MapLimitRangeDefaults(new V1LimitRangeList
        {
            Items =
            [
                new V1LimitRange
                {
                    Spec = new V1LimitRangeSpec
                    {
                        Limits =
                        [
                            new V1LimitRangeItem
                            {
                                Type = "Container",
                                DefaultProperty = new Dictionary<string, ResourceQuantity> { ["memory"] = new("512Mi") },
                            },
                        ],
                    },
                },
            ],
        });

        var decision = KubernetesResourceFill.Decide(
            null, 1, new NamespaceResourceConstraints
            {
                Quotas = [Quota("q", (FillResource.RequestsMemory, Gi, 0), (FillResource.LimitsMemory, Gi, 0))],
                LimitRangeDefaults = covered,
            });

        decision.Fills.Should().BeEmpty();
        decision.Degradation.Should().BeNull();
    }

    [Fact]
    public void A_quota_on_limits_only_fills_the_request_too_so_the_cluster_does_not_pin_it_to_the_limit()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsCpu, 4000, 0), (FillResource.LimitsMemory, 4 * Gi, 0)));

        decision.Fills.Should().Contain(new KeyValuePair<FillResource, long>(FillResource.RequestsCpu, 10))
            .And.Contain(new KeyValuePair<FillResource, long>(FillResource.RequestsMemory, 32 * Mi))
            .And.Contain(new KeyValuePair<FillResource, long>(FillResource.LimitsCpu, 1000))
            .And.Contain(new KeyValuePair<FillResource, long>(FillResource.LimitsMemory, Gi));
        decision.Degradation!.Message.Should().Contain("requests.cpu 10m").And.Contain("requests.memory 32Mi");
    }

    [Fact]
    public void A_quota_on_limits_only_leaves_a_request_the_workload_declares_or_a_limit_range_covers()
    {
        var declared = Decide(
            new ResolvedResources { RequestsMemory = "64Mi" }, 1, Quota("q", (FillResource.LimitsMemory, 4 * Gi, 0)));
        var covered = KubernetesResourceFill.Decide(
            null,
            1,
            Constraints([Quota("q", (FillResource.LimitsMemory, 4 * Gi, 0))], FillResource.RequestsMemory));

        declared.Fills.Keys.Should().BeEquivalentTo([FillResource.LimitsMemory]);
        covered.Fills.Keys.Should().BeEquivalentTo([FillResource.LimitsMemory]);
    }

    [Fact]
    public void A_quota_on_limits_that_cannot_hold_the_default_request_is_a_refusal()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsMemory, 16 * Mi, 0)));

        decision.Refusal.Should().Contain("'q'").And.Contain("limits.memory");
    }

    [Fact]
    public void The_pods_the_instance_already_runs_are_returned_to_the_room_so_a_second_apply_decides_what_the_first_did()
    {
        var first = KubernetesResourceFill.Decide(null, 1, Constraints([Quota("q", (FillResource.LimitsMemory, Gi, 0))]));
        var second = KubernetesResourceFill.Decide(
            null,
            1,
            Constraints([Quota("q", (FillResource.LimitsMemory, Gi, Gi))]) with
            {
                OwnUsage = new Dictionary<FillResource, long> { [FillResource.LimitsMemory] = Gi },
            });

        first.Refusal.Should().BeNull();
        second.Refusal.Should().BeNull();
        second.Fills.Should().BeEquivalentTo(first.Fills);
    }

    [Fact]
    public void A_quota_of_one_and_a_half_Gi_gives_the_same_limit_on_every_apply()
    {
        var quota = Quota("q", (FillResource.LimitsMemory, 1536 * Mi, 0));
        var first = KubernetesResourceFill.Decide(null, 1, Constraints([quota]));
        var usedByFirst = first.Fills[FillResource.LimitsMemory];
        var again = KubernetesResourceFill.Decide(
            null,
            1,
            Constraints([Quota("q", (FillResource.LimitsMemory, 1536 * Mi, usedByFirst))]) with
            {
                OwnUsage = new Dictionary<FillResource, long> { [FillResource.LimitsMemory] = usedByFirst },
            });

        again.Fills.Should().BeEquivalentTo(first.Fills);
    }

    [Fact]
    public void Pods_of_other_workloads_still_count_against_the_room()
    {
        var decision = KubernetesResourceFill.Decide(
            null,
            1,
            Constraints([Quota("q", (FillResource.LimitsMemory, Gi, 768 * Mi))]) with
            {
                OwnUsage = new Dictionary<FillResource, long> { [FillResource.LimitsMemory] = 256 * Mi },
            });

        decision.Fills[FillResource.LimitsMemory].Should().Be(512 * Mi);
    }

    [Fact]
    public void A_rolling_service_shares_the_room_between_its_replicas_and_the_surge_pod()
    {
        var spec = ServiceSpec() with { Replicas = 3 };

        KubernetesResourceFill.PodSharesOf(spec).Should().Be(3 + KubernetesWorkloadRenderer.RollingMaxSurge);
        KubernetesResourceFill.Decide(null, KubernetesResourceFill.PodSharesOf(spec), Constraints([Quota("q", (FillResource.LimitsMemory, 2 * Gi, 0))]))
            .Fills[FillResource.LimitsMemory].Should().Be(512 * Mi);
    }

    [Fact]
    public void A_per_node_workload_keeps_the_whole_room_and_a_service_leaves_room_for_the_surge_pod_whatever_its_strategy()
    {
        KubernetesResourceFill.PodSharesOf(ServiceSpec()).Should().Be(1 + KubernetesWorkloadRenderer.RollingMaxSurge);
        KubernetesResourceFill.PodSharesOf(ServiceSpec() with { Kind = WorkloadKind.SingleNode }).Should().Be(1);
        KubernetesResourceFill.PodSharesOf(ServiceSpec() with { Kind = WorkloadKind.PerNode }).Should().Be(1);
    }

    [Fact]
    public void Scaling_from_one_replica_to_two_leaves_room_for_the_surge_pod_next_to_the_old_pod()
    {
        var one = Decide(null, KubernetesResourceFill.PodSharesOf(ServiceSpec()), Quota("q", (FillResource.LimitsMemory, 2 * Gi, 0)));
        var oldPod = one.Fills[FillResource.LimitsMemory];

        var two = KubernetesResourceFill.Decide(
            null,
            KubernetesResourceFill.PodSharesOf(ServiceSpec() with { Replicas = 2 }),
            Constraints([Quota("q", (FillResource.LimitsMemory, 2 * Gi, oldPod))]) with
            {
                OwnUsage = new Dictionary<FillResource, long> { [FillResource.LimitsMemory] = oldPod },
            });

        two.Refusal.Should().BeNull();
        two.Fills[FillResource.LimitsMemory].Should().Be(2 * Gi / 3);
    }

    [Fact]
    public void A_refusal_names_the_number_of_pods_that_share_the_room()
    {
        var decision = Decide(null, 4, Quota("q", (FillResource.RequestsMemory, 64 * Mi, 0)));

        decision.Refusal.Should().Contain("16Mi of requests.memory for each of the 4 pods that share it");
    }

    [Fact]
    public void A_limit_with_less_than_a_core_of_room_is_capped_at_the_room()
    {
        var decision = Decide(null, 1, Quota("q", (FillResource.LimitsCpu, 4000, 3500)));

        decision.Refusal.Should().BeNull();
        decision.Fills[FillResource.LimitsCpu].Should().Be(500);
        decision.Degradation!.Message.Should().Contain("limits.cpu 500m");
    }

    [Fact]
    public void An_over_used_quota_is_refused_with_no_room_left_and_not_a_negative_amount()
    {
        var decision = Decide(null, 1, Quota("over", (FillResource.LimitsMemory, Gi, 2 * Gi)));

        decision.Refusal.Should().Contain("leaves 0 of limits.memory").And.NotContain("-");
    }

    [Fact]
    public void A_scan_shares_the_room_between_its_nodes()
    {
        var scan = ServiceSpec() with { Kind = WorkloadKind.ScanPerNode, ScanReadyNodeNames = ["a", "b", "c", "d"] };

        KubernetesResourceFill.PodSharesOf(scan).Should().Be(4);
        KubernetesResourceFill.PodSharesOf(scan with { ScanReadyNodeNames = null }).Should().Be(1);
        KubernetesResourceFill.PodSharesOf(scan with { ScanReadyNodeNames = [] }).Should().Be(1);
        KubernetesResourceFill.Decide(null, 4, Constraints([Quota("q", (FillResource.LimitsMemory, 2 * Gi, 0))]))
            .Fills[FillResource.LimitsMemory].Should().Be(512 * Mi);
    }
}
