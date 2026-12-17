using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Abstractions.Tests.Network;

public sealed class NetworkAttachmentSlotModeTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string Slot = "camerasNetwork";

    private static WorkloadManifest Manifest(bool hostNetwork = false)
        => new()
        {
            Id = "media-plane",
            DisplayName = "Media plane",
            Image = new WorkloadImage { Ref = "reg/media", Digest = "sha256:" + new string('a', 64) },
            Kind = WorkloadKind.Service,
            Network = new WorkloadNetwork
            {
                HostNetwork = hostNetwork,
                Attachments = [new WorkloadNetworkAttachmentSlot { Parameter = Slot }],
            },
            Parameters = [new WorkloadParameter { Name = Slot, Type = WorkloadParameterType.NetworkAttachment }],
            Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        };

    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs)
        => pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static WorkloadDesiredSpec Spec(WorkloadManifest manifest, Dictionary<string, string?> operatorValues)
    {
        var provider = StandInProviders.Kubernetes;
        var resolved = WorkloadParameterResolver.Resolve(manifest, operatorValues, provider);
        return WorkloadDesiredSpecFactory.Compute(
            manifest,
            new WorkloadOrchestratorSettings(),
            resolved,
            new WorkloadBootstrapContext { InstanceId = InstanceId, SecretName = "s" },
            provider,
            DefaultWorkloadResourceNamer.Instance,
            Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            "com.reeve.media",
            InstanceId,
            "install-1");
    }

    private static Action Resolving(WorkloadManifest manifest, Dictionary<string, string?> operatorValues)
        => () => WorkloadParameterResolver.Resolve(manifest, operatorValues, StandInProviders.Kubernetes);

    [Fact]
    public void A_filled_slot_alone_attaches_the_workload_to_that_network()
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        spec.Network.Attachments.Should().Equal("vlan30-media");
        spec.Network.HostNetwork.Should().BeFalse();
    }

    [Fact]
    public void A_filled_slot_and_the_reserved_attachments_are_attached_together_reserved_first()
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media"), ("network.attachments", "iot-macvlan")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        spec.Network.Attachments.Should().Equal("iot-macvlan", "vlan30-media");
    }

    [Fact]
    public void An_explicit_operator_network_mode_with_only_a_filled_slot_is_accepted()
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media"), ("network.mode", "operatorNetwork")));

        spec.Network!.Attachments.Should().Equal("vlan30-media");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_slot_leaves_the_workload_on_the_cluster_network(string? slotValue)
    {
        var spec = Spec(Manifest(), Values((Slot, slotValue)));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.Cluster);
        spec.Network.Attachments.Should().BeEmpty();
    }

    [Theory]
    [InlineData("cluster")]
    [InlineData("hostNetwork")]
    public void An_explicit_mode_that_would_drop_a_filled_slot_is_refused_naming_the_slot(string mode)
    {
        var act = Resolving(Manifest(), Values((Slot, "vlan30-media"), ("network.mode", mode)));

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain(Slot).And.Contain(mode).And.Contain("operatorNetwork");
    }

    [Fact]
    public void A_manifest_declaring_host_network_refuses_a_filled_slot_when_no_mode_is_chosen()
    {
        var act = Resolving(Manifest(hostNetwork: true), Values((Slot, "vlan30-media")));

        act.Should().Throw<WorkloadParameterResolutionException>().Which.Message.Should().Contain(Slot);
    }

    [Fact]
    public void Operator_network_mode_with_neither_the_slot_nor_the_reserved_attachments_is_refused()
    {
        var act = Resolving(Manifest(), Values(("network.mode", "operatorNetwork")));

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain("requires at least one network attachment");
    }

    [Fact]
    public void A_slot_value_that_is_not_a_legal_network_name_on_kubernetes_is_refused()
    {
        var act = Resolving(Manifest(), Values((Slot, "Vlan_30")));

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain("RFC-1123").And.Contain("Vlan_30");
    }

    [Fact]
    public void More_networks_than_the_limit_across_the_slot_and_the_reserved_list_are_refused()
    {
        var reserved = string.Join(',', Enumerable.Range(0, 5).Select(i => $"net-a{i}"));
        var slot = string.Join(',', Enumerable.Range(0, 5).Select(i => $"net-b{i}"));

        var act = Resolving(Manifest(), Values(("network.attachments", reserved), (Slot, slot)));

        act.Should().Throw<WorkloadParameterResolutionException>().Which.Message.Should().Contain("at most");
    }

    [Fact]
    public void The_privilege_requirements_of_a_slot_only_deploy_are_those_of_the_operator_network()
    {
        var resolved = WorkloadParameterResolver.Resolve(
            Manifest(), Values((Slot, "vlan30-media")), StandInProviders.Kubernetes);

        var requirements = WorkloadPrivilegeRequirements.FromWorkload(
            Manifest(), resolved.ToDictionary(p => p.Key, p => p.Value ?? string.Empty, StringComparer.Ordinal));

        requirements.NetworkMode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        requirements.HostNetwork.Should().BeFalse();
    }

    [Fact]
    public void Filling_the_slot_moves_the_spec_hash()
    {
        var attached = Spec(Manifest(), Values((Slot, "vlan30-media")));
        var detached = Spec(Manifest(), Values((Slot, null)));
        var otherNetwork = Spec(Manifest(), Values((Slot, "vlan40-media")));

        attached.SpecHash.Should().NotBe(detached.SpecHash).And.NotBe(otherNetwork.SpecHash);
    }

    [Fact]
    public void The_network_mode_form_field_has_no_default_so_a_filled_slot_is_not_overridden_by_a_submitted_one()
    {
        var resolved = WorkloadParameterResolver.Resolve(Manifest(), Values((Slot, "vlan30-media")), StandInProviders.Kubernetes);

        resolved["network.mode"].Should().BeNull();
    }
}
