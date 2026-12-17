using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Domain.Network;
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
    public void A_filled_slot_alone_leaves_the_workload_on_the_cluster_network_and_says_why()
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.Cluster);
        spec.Network.Attachments.Should().BeEmpty();
        spec.Degradations.Should().ContainSingle().Which.Should().Match<WorkloadFeatureDegradation>(d =>
            d.Feature == WorkloadFeature.OperatorNetworks && d.Reason == WorkloadDegradationReason.InvalidValue);
        spec.Degradations.Should().ContainSingle().Which.Message
            .Should().Contain(Slot).And.Contain("'cluster'").And.Contain("operatorNetwork");
    }

    [Fact]
    public void A_filled_slot_and_the_reserved_attachments_are_attached_together_reserved_first()
    {
        var spec = Spec(Manifest(), Values(
            (Slot, "vlan30-media"), ("network.attachments", "iot-macvlan"), ("network.mode", "operatorNetwork")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        spec.Network.Attachments.Should().Equal("iot-macvlan", "vlan30-media");
        spec.Degradations.Should().BeEmpty();
    }

    [Fact]
    public void An_explicit_operator_network_mode_with_only_a_filled_slot_is_accepted()
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media"), ("network.mode", "operatorNetwork")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        spec.Network.Attachments.Should().Equal("vlan30-media");
        spec.Degradations.Should().BeEmpty();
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
        spec.Degradations.Should().BeEmpty();
    }

    [Theory]
    [InlineData("cluster")]
    [InlineData("hostNetwork")]
    public void A_stored_mode_that_does_not_attach_keeps_a_filled_slot_unapplied_and_reports_it(string mode)
    {
        var spec = Spec(Manifest(), Values((Slot, "vlan30-media"), ("network.mode", mode)));

        spec.Network!.Attachments.Should().BeEmpty();
        spec.Network.HostNetwork.Should().Be(mode == "hostNetwork");
        spec.Degradations.Should().ContainSingle().Which.Should().Match<WorkloadFeatureDegradation>(d =>
            d.Feature == WorkloadFeature.OperatorNetworks && d.Reason == WorkloadDegradationReason.InvalidValue);
        spec.Degradations.Should().ContainSingle().Which.Message
            .Should().Contain(Slot).And.Contain($"'{mode}'").And.Contain("operatorNetwork");
    }

    [Fact]
    public void A_manifest_declaring_host_network_applies_no_filled_slot_and_reports_it()
    {
        var spec = Spec(Manifest(hostNetwork: true), Values((Slot, "vlan30-media")));

        spec.Network!.Mode.Should().Be(WorkloadNetworkMode.HostNetwork);
        spec.Network.Attachments.Should().BeEmpty();
        spec.Degradations.Should().ContainSingle().Which.Should().Match<WorkloadFeatureDegradation>(d =>
            d.Feature == WorkloadFeature.OperatorNetworks && d.Reason == WorkloadDegradationReason.InvalidValue);
        spec.Degradations.Should().ContainSingle().Which.Message.Should().Contain(Slot).And.Contain("'hostNetwork'");
    }

    [Theory]
    [InlineData("cluster")]
    [InlineData("hostNetwork")]
    public void A_stored_slot_that_is_not_a_legal_network_name_does_not_park_a_workload_that_does_not_apply_it(string mode)
    {
        var spec = Spec(Manifest(), Values((Slot, "Vlan_30"), ("network.mode", mode)));

        spec.Network!.Attachments.Should().BeEmpty();
    }

    [Fact]
    public void Operator_network_mode_with_neither_the_slot_nor_the_reserved_attachments_is_refused()
    {
        var act = Resolving(Manifest(), Values(("network.mode", "operatorNetwork")));

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain("requires at least one network attachment");
    }

    [Fact]
    public void A_slot_value_that_is_not_a_legal_network_name_on_kubernetes_is_refused_where_it_is_applied()
    {
        var act = Resolving(Manifest(), Values((Slot, "Vlan_30"), ("network.mode", "operatorNetwork")));

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain("RFC-1123").And.Contain("Vlan_30");
    }

    [Fact]
    public void More_networks_than_the_limit_across_the_slot_and_the_reserved_list_are_refused()
    {
        var reserved = string.Join(',', Enumerable.Range(0, 5).Select(i => $"net-a{i}"));
        var slot = string.Join(',', Enumerable.Range(0, 5).Select(i => $"net-b{i}"));

        var act = Resolving(Manifest(), Values(("network.attachments", reserved), (Slot, slot), ("network.mode", "operatorNetwork")));

        act.Should().Throw<WorkloadParameterResolutionException>().Which.Message.Should().Contain("at most");
    }

    [Fact]
    public void The_privilege_requirements_of_an_operator_network_slot_only_deploy_are_those_of_the_operator_network()
    {
        var values = Values((Slot, "vlan30-media"), ("network.mode", "operatorNetwork"));
        var resolved = WorkloadParameterResolver.Resolve(Manifest(), values, StandInProviders.Kubernetes);

        var requirements = WorkloadPrivilegeRequirements.FromWorkload(Manifest(), Plain(resolved));

        requirements.NetworkMode.Should().Be(WorkloadNetworkMode.OperatorNetwork);
        requirements.HostNetwork.Should().BeFalse();
    }

    [Fact]
    public void The_public_attachment_list_returns_the_names_the_spec_applies()
    {
        var values = Values(
            (Slot, "vlan30-media, iot-macvlan"), ("network.attachments", "iot-macvlan"), ("network.mode", "operatorNetwork"));
        var manifest = Manifest();
        var resolved = Plain(WorkloadParameterResolver.Resolve(manifest, values, StandInProviders.Kubernetes));

        var attachments = WorkloadNetworkAttachments.Resolve(manifest, resolved);

        attachments.Should().Equal("iot-macvlan", "vlan30-media");
        attachments.Should().Equal(Spec(manifest, values).Network!.Attachments);
    }

    [Theory]
    [InlineData("cluster")]
    [InlineData("hostNetwork")]
    public void The_public_attachment_list_is_empty_where_the_mode_applies_no_attachment(string mode)
    {
        var manifest = Manifest();
        var resolved = Plain(WorkloadParameterResolver.Resolve(
            manifest, Values((Slot, "vlan30-media"), ("network.mode", mode)), StandInProviders.Kubernetes));

        WorkloadNetworkAttachments.Resolve(manifest, resolved).Should().BeEmpty();
    }

    private static Dictionary<string, string> Plain(IReadOnlyDictionary<string, string?> resolved)
        => resolved.ToDictionary(p => p.Key, p => p.Value ?? string.Empty, StringComparer.Ordinal);

    [Fact]
    public void Filling_the_slot_under_the_operator_network_mode_moves_the_spec_hash()
    {
        const string OperatorMode = "operatorNetwork";
        var attached = Spec(Manifest(), Values((Slot, "vlan30-media"), ("network.mode", OperatorMode)));
        var otherNetwork = Spec(Manifest(), Values((Slot, "vlan40-media"), ("network.mode", OperatorMode)));
        var unattached = Spec(Manifest(), Values((Slot, "vlan30-media")));

        attached.SpecHash.Should().NotBe(otherNetwork.SpecHash).And.NotBe(unattached.SpecHash);
    }

    [Fact]
    public void The_network_mode_defaults_to_cluster_and_to_host_network_for_a_manifest_that_declares_it()
    {
        WorkloadParameterResolver.Resolve(Manifest(), Values(), StandInProviders.Kubernetes)["network.mode"]
            .Should().Be("cluster");
        WorkloadParameterResolver.Resolve(Manifest(hostNetwork: true), Values(), StandInProviders.Kubernetes)["network.mode"]
            .Should().Be("hostNetwork");
    }
}
