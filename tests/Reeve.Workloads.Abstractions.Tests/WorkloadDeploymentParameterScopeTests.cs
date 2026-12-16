using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Network;
using Xunit;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Domain.Network;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class WorkloadDeploymentParameterScopeTests
{
    [Fact]
    public void A_declared_name_is_kept_and_an_undeclared_one_is_dropped()
    {
        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            Workload(parameters: ["mine"]),
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["mine"] = "a", ["theirs"] = "b" });

        scoped.Should().ContainKey("mine").And.NotContainKey("theirs");
    }

    [Theory]
    [InlineData("security.runAsUser", "1000")]
    [InlineData("security.runAsGroup", "1000")]
    [InlineData("security.fsGroup", "1000")]
    [InlineData("security.readOnlyRootFilesystem", "true")]
    public void The_operators_security_settings_are_kept_for_every_workload(string name, string value)
        => WorkloadDeploymentParameterScope.ForWorkload(
                Workload(), new Dictionary<string, string?>(StringComparer.Ordinal) { [name] = value })
            .Should().ContainKey(name).WhoseValue.Should().Be(value);

    [Fact]
    public void The_user_namespace_switch_is_kept_for_every_workload()
        => WorkloadDeploymentParameterScope.ForWorkload(
                Workload(), new Dictionary<string, string?>(StringComparer.Ordinal) { ["security.userNamespace"] = "true" })
            .Should().ContainKey("security.userNamespace").WhoseValue.Should().Be("true");

    [Fact]
    public void The_restore_binding_for_a_declared_volume_is_kept()
    {
        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            Workload(volumes: ["data"]),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["existingClaim.data"] = "pvc-1",
                ["existingClaim.other"] = "pvc-2",
            });

        scoped.Should().ContainKey("existingClaim.data").And.NotContainKey("existingClaim.other");
    }

    [Fact]
    public void An_ambiguous_restore_binding_is_dropped_even_though_this_workload_declares_the_volume()
    {
        var deployment = Deployment(Workload("a", volumes: ["shared"]), Workload("b", volumes: ["shared"]));
        var ambiguous = WorkloadDeploymentParameterScope.AmbiguousExistingClaimKeys(deployment);

        ambiguous.Should().Contain("existingClaim.shared");

        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            deployment.Workloads[0],
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["existingClaim.shared"] = "pvc-1" },
            ambiguous);

        scoped.Should().BeEmpty();
    }

    [Fact]
    public void A_volume_id_repeated_inside_ONE_workload_is_not_ambiguous()
    {
        var deployment = Deployment(Workload("a", volumes: ["data", "data"]));

        WorkloadDeploymentParameterScope.AmbiguousExistingClaimKeys(deployment).Should().BeEmpty();
    }

    [Fact]
    public void The_network_pair_survives_for_a_workload_that_reserves_it()
    {
        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            Workload(hostNetwork: true),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [WorkloadNetworkAttachmentGrammar.NetworkModeParameter] = "operatorNetwork",
                [WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter] = "vlan",
            });

        scoped.Should().ContainKeys(
            WorkloadNetworkAttachmentGrammar.NetworkModeParameter,
            WorkloadNetworkAttachmentGrammar.NetworkAttachmentsParameter);
    }

    [Fact]
    public void The_network_pair_is_dropped_for_a_workload_that_reserves_nothing()
    {
        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            Workload(),
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [WorkloadNetworkAttachmentGrammar.NetworkModeParameter] = "operatorNetwork",
            });

        scoped.Should().BeEmpty();
    }

    [Fact]
    public void The_indexed_keys_of_a_multi_slot_device_are_kept_and_a_single_slot_device_adds_none()
    {
        var workload = Workload() with
        {
            Privileges = new WorkloadPrivileges
            {
                Devices =
                [
                    new WorkloadDevice { Parameter = "radios", MaxCount = 2 },
                    new WorkloadDevice { Parameter = "single", MaxCount = 1 },
                    new WorkloadDevice { Parameter = "", MaxCount = 3 },
                ],
            },
        };

        var scoped = WorkloadDeploymentParameterScope.ForWorkload(
            workload,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["radios[0]"] = "/dev/a",
                ["radios[1]"] = "/dev/b",
                ["radios[2]"] = "/dev/c",
                ["single[0]"] = "/dev/d",
                ["[0]"] = "/dev/e",
            });

        scoped.Keys.Should().BeEquivalentTo("radios[0]", "radios[1]");
    }

    [Fact]
    public void A_workload_with_an_external_port_keeps_every_external_service_parameter()
    {
        var scoped = WorkloadDeploymentParameterScope.ForWorkload(ExternalWorkload(), Values(
            ("network.externalService", "loadBalancer"),
            ("network.loadBalancerIP", "192.0.2.10"),
            ("network.externalTrafficPolicy", "Local"),
            ("network.serviceAnnotations", "a=b"),
            ("unknown.key", "x")));

        scoped.Keys.Should().BeEquivalentTo(
            "network.externalService", "network.loadBalancerIP", "network.externalTrafficPolicy", "network.serviceAnnotations");
    }

    [Fact]
    public void The_external_service_parameters_are_dropped_for_a_workload_without_an_external_port()
        => WorkloadDeploymentParameterScope.ForWorkload(Workload(), Values(("network.externalService", "loadBalancer")))
            .Should().BeEmpty();

    [Theory]
    [InlineData("nodeSelector")]
    [InlineData("resources.limits.memory")]
    [InlineData("resources.requests.cpu")]
    public void The_placement_and_resource_overrides_are_kept_for_every_workload(string name)
        => WorkloadDeploymentParameterScope.ForWorkload(Workload(), Values((name, "v")))
            .Should().ContainKey(name);

    [Fact]
    public void A_workload_with_a_volume_keeps_its_size_override_and_not_another_workloads()
        => WorkloadDeploymentParameterScope.ForWorkload(
                Workload(volumes: ["data"]), Values(("volumeSize.data", "1Gi"), ("volumeSize.other", "1Gi")))
            .Keys.Should().BeEquivalentTo("volumeSize.data");

    private static Dictionary<string, string?> Values(params (string Name, string Value)[] values)
        => values.ToDictionary(v => v.Name, v => (string?)v.Value, StringComparer.Ordinal);

    private static WorkloadManifest ExternalWorkload() => Workload() with
    {
        Network = new WorkloadNetwork
        {
            Ports = [new WorkloadPort { Name = "media", Port = 8189, Protocol = "UDP", External = true }],
        },
    };

    private static DeploymentManifest Deployment(params WorkloadManifest[] workloads) =>
        new() { SchemaVersion = 1, Workloads = workloads };

    private static WorkloadManifest Workload(
        string id = "controller",
        string[]? parameters = null,
        string[]? volumes = null,
        bool hostNetwork = false) => new()
    {
        Id = id,
        DisplayName = id,
        Image = new WorkloadImage { Component = "controller" },
        Kind = WorkloadKind.Service,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        Parameters = (parameters ?? [])
            .Select(name => new WorkloadParameter { Name = name, Type = WorkloadParameterType.Text })
            .ToList(),
        Volumes = (volumes ?? [])
            .Select(volumeId => new WorkloadVolume
            {
                Id = volumeId,
                MountPath = "/d",
                Size = "64Mi",
                Criticality = VolumeCriticality.Recoverable,
            })
            .ToList(),
        Network = hostNetwork ? new WorkloadNetwork { HostNetwork = true } : null,
    };
}
