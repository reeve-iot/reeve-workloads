using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Entities.Documents;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class WorkloadExternalServiceAndDeviceResourceTests
{
    private static readonly Guid InstanceId = Guid.Parse("21111111-2222-3333-4444-555555555555");
    private const string Digest = "sha256:" + "2222222222222222222222222222222222222222222222222222222222222222";

    private static WorkloadManifest Plane(bool external = true) => new()
    {
        Id = "media-plane",
        DisplayName = "Media plane",
        Image = new WorkloadImage { Ref = "ghcr.io/reeve/media-plane", Digest = Digest, Platforms = ["linux/amd64"] },
        Kind = WorkloadKind.Service,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        Network = new WorkloadNetwork
        {
            Ports =
            [
                new WorkloadPort { Name = "media-udp", Port = 8189, Protocol = "UDP", External = external },
                new WorkloadPort { Name = "media-tcp", Port = 8189, Protocol = "TCP", External = external },
                new WorkloadPort { Name = "control", Port = 9997, Protocol = "TCP" },
            ],
        },
    };

    private static WorkloadManifest WithGpuResource() => Plane(external: false) with
    {
        Parameters = [new WorkloadParameter { Name = "gpuResource", Type = WorkloadParameterType.Text }],
        Privileges = new WorkloadPrivileges
        {
            DeviceResources = [new WorkloadDeviceResource { Parameter = "gpuResource", Description = "GPU" }],
        },
    };

    private static WorkloadDesiredSpec Compute(
        WorkloadManifest wl, IReadOnlyDictionary<string, string?> values, WorkloadProviderDescriptor provider)
        => WorkloadDesiredSpecFactory.Compute(
            wl,
            new WorkloadOrchestratorSettings { Mirrors = [] },
            WorkloadParameterResolver.Resolve(wl, values, provider),
            new WorkloadBootstrapContext
            {
                InstanceId = InstanceId,
                Values = new Dictionary<string, BootstrapValue>(StringComparer.Ordinal),
                HostEnv = [],
                SecretName = "secret",
            },
            provider,
            DefaultWorkloadResourceNamer.Instance,
            Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            "com.reeve.media",
            InstanceId,
            "install-1");

    private static Dictionary<string, string?> Values(params (string Name, string Value)[] values)
        => values.ToDictionary(v => v.Name, v => (string?)v.Value, StringComparer.Ordinal);

    [Fact]
    public void A_stored_load_balancer_choice_survives_the_deployment_scope_into_the_spec()
    {
        var plane = Plane();
        var stored = WorkloadDeploymentParameterScope.ForWorkload(plane, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["network.externalService"] = "loadBalancer",
            ["network.loadBalancerIP"] = "192.0.2.10",
            ["lanHost"] = "elsewhere",
        });

        var spec = Compute(plane, stored, StandInProviders.Kubernetes);

        spec.Network!.External!.Type.Should().Be("LoadBalancer");
        spec.Network.External.LoadBalancerIp.Should().Be("192.0.2.10");
    }

    [Fact]
    public void Host_on_docker_publishes_each_external_port_on_its_own_number_and_leaves_the_others_inside()
    {
        var spec = Compute(Plane(), Values(("network.externalService", "host")), StandInProviders.Docker);

        spec.Network!.Ports.Select(p => (p.Name, p.HostPort, p.External)).Should().Equal(
            ("media-udp", 8189, true), ("media-tcp", 8189, true), ("control", (int?)null, false));
        spec.Network.External.Should().BeNull();
        spec.Degradations.Should().BeEmpty();
    }

    [Fact]
    public void Host_on_kubernetes_publishes_nothing_and_is_reported()
    {
        var host = Compute(Plane(), Values(("network.externalService", "host")), StandInProviders.Kubernetes);
        var none = Compute(Plane(), Values(), StandInProviders.Kubernetes);

        host.Network!.Ports.Should().OnlyContain(p => p.HostPort == null);
        host.SpecHash.Should().Be(none.SpecHash);
        host.Degradations.Should().ContainSingle(d => d.Feature == WorkloadFeature.HostPort)
            .Which.Message.Should().Contain("media-udp on 8189");
    }

    [Fact]
    public void A_load_balancer_on_kubernetes_carries_the_operators_address_policy_and_annotations()
    {
        var spec = Compute(Plane(), Values(
                ("network.externalService", "loadBalancer"),
                ("network.loadBalancerIP", " 192.0.2.10 "),
                ("network.externalTrafficPolicy", "Local"),
                ("network.serviceAnnotations", "lb.example.com/pool=media, lb.example.com/shared=no")),
            StandInProviders.Kubernetes);

        var external = spec.Network!.External!;
        external.Type.Should().Be("LoadBalancer");
        external.LoadBalancerIp.Should().Be("192.0.2.10");
        external.ExternalTrafficPolicy.Should().Be("Local");
        external.Annotations.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["lb.example.com/pool"] = "media",
            ["lb.example.com/shared"] = "no",
        });
        spec.Degradations.Should().BeEmpty();
    }

    [Fact]
    public void Each_service_choice_moves_the_hash_and_none_publishes_nothing()
    {
        var none = Compute(Plane(), Values(), StandInProviders.Kubernetes);
        var nodePort = Compute(Plane(), Values(("network.externalService", "nodePort")), StandInProviders.Kubernetes);
        var loadBalancer = Compute(Plane(), Values(("network.externalService", "loadBalancer")), StandInProviders.Kubernetes);

        none.Network!.External.Should().BeNull();
        nodePort.Network!.External!.Type.Should().Be("NodePort");
        new[] { none.SpecHash, nodePort.SpecHash, loadBalancer.SpecHash }.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void A_service_on_docker_is_not_published_and_is_reported()
    {
        var spec = Compute(Plane(), Values(("network.externalService", "loadBalancer")), StandInProviders.Docker);
        var none = Compute(Plane(), Values(), StandInProviders.Docker);

        spec.Network!.External.Should().BeNull();
        spec.SpecHash.Should().Be(none.SpecHash);
        spec.Degradations.Should().ContainSingle(d => d.Feature == WorkloadFeature.ExternalService)
            .Which.Message.Should().Contain("LoadBalancer");
    }

    [Fact]
    public void Without_an_external_port_the_exposure_parameters_do_not_exist_and_publish_nothing()
    {
        var spec = Compute(Plane(external: false), Values(("network.externalService", "host")), StandInProviders.Docker);

        spec.Network!.Ports.Should().OnlyContain(p => p.HostPort == null && !p.External);
        WorkloadReservedParameters.For(Plane(external: false)).Select(p => p.Key)
            .Should().NotContain(n => n.StartsWith("network.externalService", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("network.externalService", "LoadBalancer", "network.externalService")]
    [InlineData("network.loadBalancerIP", "not-an-address", "network.loadBalancerIP")]
    [InlineData("network.externalTrafficPolicy", "local", "network.externalTrafficPolicy")]
    [InlineData("network.serviceAnnotations", "bad key=value", "network.serviceAnnotations")]
    public void An_invalid_exposure_value_is_refused_and_names_its_parameter(string name, string value, string named)
    {
        var values = Values(("network.externalService", "loadBalancer"));
        values[name] = value;

        var act = () => WorkloadParameterResolver.Resolve(Plane(), values, StandInProviders.Kubernetes);

        act.Should().Throw<WorkloadParameterResolutionException>().Which.ParameterName.Should().Be(named);
    }

    [Theory]
    [InlineData("nodePort", "network.loadBalancerIP", "192.0.2.10")]
    [InlineData("none", "network.externalTrafficPolicy", "Local")]
    [InlineData("host", "network.serviceAnnotations", "a.example.com/b=c")]
    [InlineData("nodePort", "network.loadBalancerIP", "not-an-ip")]
    [InlineData("none", "network.externalTrafficPolicy", "bogus")]
    [InlineData("host", "network.serviceAnnotations", "bad key=x")]
    public void A_service_detail_the_choice_does_not_use_is_left_out_so_switching_back_needs_no_cleanup(
        string choice, string name, string value)
    {
        var provider = choice == "host" ? StandInProviders.Docker : StandInProviders.Kubernetes;
        var with = Compute(Plane(), Values(("network.externalService", choice), (name, value)), provider);
        var without = Compute(Plane(), Values(("network.externalService", choice)), provider);

        with.SpecHash.Should().Be(without.SpecHash);
        with.Network!.External?.LoadBalancerIp.Should().BeNull();
    }

    [Theory]
    [InlineData("10.1")]
    [InlineData("0x0a.0.0.1")]
    [InlineData("010.0.0.1")]
    [InlineData("[2001:db8::1]:80")]
    [InlineData("2001:0db8::1")]
    public void A_load_balancer_address_not_written_as_four_decimals_is_refused(string value)
    {
        var act = () => WorkloadParameterResolver.Resolve(
            Plane(), Values(("network.externalService", "loadBalancer"), ("network.loadBalancerIP", value)), StandInProviders.Kubernetes);

        act.Should().Throw<WorkloadParameterResolutionException>().Which.ParameterName.Should().Be("network.loadBalancerIP");
    }

    [Fact]
    public void Marking_a_port_external_moves_no_hash_until_a_service_publishes_it()
    {
        foreach (var provider in new[] { StandInProviders.Kubernetes, StandInProviders.Docker })
        {
            Compute(Plane(external: true), Values(), provider).SpecHash
                .Should().Be(Compute(Plane(external: false), Values(), provider).SpecHash, provider.DisplayName);
        }
    }

    [Fact]
    public void Host_together_with_an_explicit_host_port_on_an_external_port_is_refused_naming_both()
    {
        var act = () => WorkloadParameterResolver.Resolve(
            Plane(), Values(("network.externalService", "host"), ("port.media-udp.hostPort", "18189")), StandInProviders.Docker);

        act.Should().Throw<WorkloadParameterResolutionException>()
            .Which.Message.Should().Contain("network.externalService").And.Contain("port.media-udp.hostPort");
    }

    [Fact]
    public void A_device_resource_on_kubernetes_is_granted_without_privileged_mode()
    {
        var spec = Compute(WithGpuResource(), Values(("gpuResource", " gpu.intel.com/i915 ")), StandInProviders.Kubernetes);
        var without = Compute(WithGpuResource(), Values(), StandInProviders.Kubernetes);

        spec.Privileges!.DeviceResources.Should().Equal("gpu.intel.com/i915");
        spec.Privileges.EffectivePrivileged.Should().BeFalse();
        spec.Degradations.Should().BeEmpty();
        spec.SpecHash.Should().NotBe(without.SpecHash);
    }

    [Fact]
    public void A_device_resource_on_docker_grants_nothing_and_is_reported()
    {
        var spec = Compute(WithGpuResource(), Values(("gpuResource", "gpu.intel.com/i915")), StandInProviders.Docker);
        var without = Compute(WithGpuResource(), Values(), StandInProviders.Docker);

        (spec.Privileges?.DeviceResources ?? []).Should().BeEmpty();
        spec.SpecHash.Should().Be(without.SpecHash);
        spec.Degradations.Should().ContainSingle(d => d.Feature == WorkloadFeature.DeviceResource)
            .Which.Message.Should().Contain("gpu.intel.com/i915");
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("nvidia")]
    [InlineData("kubernetes.io/gpu")]
    [InlineData("example.kubernetes.io/gpu")]
    [InlineData("gpu.intel.com/i 915")]
    [InlineData("requests.example.com/gpu")]
    [InlineData("notkubernetes.io/gpu")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.ccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc.ddddddddddddddddddddddddddddddddddddddddddddddddddddddd.io/gpu")]
    public void A_device_resource_that_is_not_an_extended_resource_name_is_refused(string value)
    {
        var act = () => WorkloadParameterResolver.Resolve(WithGpuResource(), Values(("gpuResource", value)), StandInProviders.Kubernetes);

        act.Should().Throw<WorkloadParameterResolutionException>().Which.ParameterName.Should().Be("gpuResource");
    }

    [Fact]
    public void Adding_a_device_resource_is_an_escalation_and_consent_without_it_does_not_cover_it()
    {
        var resolvedWith = new Dictionary<string, string>(StringComparer.Ordinal) { ["gpuResource"] = "gpu.intel.com/i915" };
        var resolvedWithout = new Dictionary<string, string>(StringComparer.Ordinal);
        var with = WorkloadPrivilegeRequirements.FromWorkload(WithGpuResource(), resolvedWith, StandInProviders.Kubernetes);
        var without = WorkloadPrivilegeRequirements.FromWorkload(WithGpuResource(), resolvedWithout, StandInProviders.Kubernetes);

        WorkloadPrivilegeRequirements.Compare(without, with).Security.Should().Be(RequirementChangeKind.Escalation);
        without.Covers(with, out var reasons).Should().BeFalse();
        reasons.Should().ContainSingle(r => r.Contains("gpu.intel.com/i915"));
        with.Fingerprint().Should().NotBe(without.Fingerprint());
    }

    [Fact]
    public void Requirements_judged_before_a_write_agree_with_the_spec_on_each_provider()
    {
        var values = Values(("gpuResource", "gpu.intel.com/i915"));
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal) { ["gpuResource"] = "gpu.intel.com/i915" };

        foreach (var provider in new[] { StandInProviders.Kubernetes, StandInProviders.Docker })
        {
            var spec = Compute(WithGpuResource(), values, provider);
            WorkloadPrivilegeRequirements.FromWorkload(WithGpuResource(), resolved, provider).DeviceResources
                .Should().BeEquivalentTo(WorkloadPrivilegeRequirements.FromDesiredSpec(spec).DeviceResources, provider.DisplayName);
        }
    }

    [Fact]
    public void The_stored_spec_document_keeps_the_external_service_and_device_resources()
    {
        var spec = Compute(WithGpuResource() with { Network = Plane().Network }, Values(
                ("gpuResource", "gpu.intel.com/i915"),
                ("network.externalService", "loadBalancer"),
                ("network.loadBalancerIP", "192.0.2.10"),
                ("network.serviceAnnotations", "lb.example.com/pool=media")),
            StandInProviders.Kubernetes);

        var restored = WorkloadDocumentMapper.FromDocument(
            WorkloadDocumentMapper.SpecMap(new Dictionary<string, WorkloadDesiredSpec> { ["media-plane"] = spec }))["media-plane"];

        restored.Network!.External.Should().BeEquivalentTo(spec.Network!.External);
        restored.Network.Ports.Select(p => p.External).Should().Equal(spec.Network.Ports.Select(p => p.External));
        restored.Privileges!.DeviceResources.Should().Equal("gpu.intel.com/i915");
        SpecHasher.Compute(restored with { SpecHash = string.Empty, Degradations = [] }, null)
            .Should().Be(SpecHasher.Compute(spec with { SpecHash = string.Empty, Degradations = [] }, null));
    }
}
