using System.Collections.Generic;
using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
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

        covered.Should().BeEquivalentTo([FillResource.LimitsMemory, FillResource.RequestsCpu]);
    }
}
