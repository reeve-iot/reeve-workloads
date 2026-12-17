using AwesomeAssertions;
using Microsoft.AspNetCore.DataProtection;
using NSubstitute;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Core.Tests;

public sealed class StoredNetworkSlotUnderNonAttachingModeTests
{
    private const string Slot = "camerasNetwork";
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private readonly DeployableParameterBuilder builder = new(
        new WorkloadParameterSecretCodec(new EphemeralDataProtectionProvider()),
        Substitute.For<IWorkloadParameterReferenceResolver>());

    private static WorkloadManifest Manifest(bool hostNetwork)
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

    private static Dictionary<string, string?> Stored(string mode, string slotValue)
        => new() { ["network.mode"] = mode, [Slot] = slotValue };

    private static WorkloadDesiredSpec Compute(
        WorkloadManifest manifest, IReadOnlyDictionary<string, string?> resolved)
        => WorkloadDesiredSpecFactory.Compute(
            manifest,
            new WorkloadOrchestratorSettings(),
            resolved,
            new WorkloadBootstrapContext { InstanceId = InstanceId, SecretName = "s" },
            KubernetesProvider.Descriptor,
            DefaultWorkloadResourceNamer.Instance,
            Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            "com.reeve.media",
            InstanceId,
            "install-1");

    [Theory]
    [InlineData(false, "cluster", "vlan30-media")]
    [InlineData(true, "hostNetwork", "vlan30-media")]
    [InlineData(false, "cluster", "Not_A_Network")]
    public async Task Reconcile_computes_the_spec_of_a_stored_slot_under_a_mode_that_attaches_nothing(
        bool hostNetwork, string mode, string slotValue)
    {
        var manifest = Manifest(hostNetwork);

        var built = await builder.BuildAsync(
            manifest, Stored(mode, slotValue), KubernetesProvider.Descriptor, DeployableParameterApplyContext.Reconcile);
        var spec = Compute(manifest, built.Values);

        spec.Network!.Attachments.Should().BeEmpty();
        spec.Network.Mode.Should().Be(hostNetwork ? WorkloadNetworkMode.HostNetwork : WorkloadNetworkMode.Cluster);
        spec.Degradations.Should().ContainSingle().Which.Should().Match<WorkloadFeatureDegradation>(d =>
            d.Feature == WorkloadFeature.OperatorNetworks && d.Reason == WorkloadDegradationReason.InvalidValue);
        spec.Degradations.Should().ContainSingle().Which.Message
            .Should().Contain(Slot).And.Contain($"'{mode}'").And.Contain("operatorNetwork");
    }

    [Fact]
    public async Task Reconcile_applies_a_stored_slot_under_the_operator_network_mode()
    {
        var manifest = Manifest(hostNetwork: false);

        var built = await builder.BuildAsync(
            manifest, Stored("operatorNetwork", "vlan30-media"), KubernetesProvider.Descriptor, DeployableParameterApplyContext.Reconcile);
        var spec = Compute(manifest, built.Values);

        spec.Network!.Attachments.Should().Equal("vlan30-media");
        spec.Degradations.Should().BeEmpty();
    }

    [Fact]
    public async Task Reconcile_refuses_the_operator_network_mode_with_no_network_anywhere()
    {
        var act = async () => await builder.BuildAsync(
            Manifest(hostNetwork: false),
            new Dictionary<string, string?> { ["network.mode"] = "operatorNetwork" },
            KubernetesProvider.Descriptor,
            DeployableParameterApplyContext.Reconcile);

        (await act.Should().ThrowAsync<WorkloadParameterResolutionException>())
            .Which.Message.Should().Contain("requires at least one network attachment");
    }
}
