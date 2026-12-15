using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Core.Network;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Docker;
using Reeve.Workloads.Providers.Kubernetes;
using Reeve.Workloads.Providers.Manual;

namespace Reeve.Workloads.Core.Tests.Network;

public sealed class ReservedParameterDescriptorProjectorTests
{
    private static readonly WorkloadManifest EveryReservedName = DeploymentManifestBuilder.Workload(
        network: new WorkloadNetwork
        {
            HostNetwork = true,
            Ports = [new WorkloadPort { Name = "api", Port = 8080, Protocol = "TCP", External = true }],
        },
        privileges: new WorkloadPrivileges { HostDbus = true },
        volumes: [new WorkloadVolume
        {
            Id = "data", MountPath = "/data", Size = "1Gi", Criticality = VolumeCriticality.Recoverable,
        }]);

    public static TheoryData<string> Providers => ["kubernetes", "docker", "manual"];

    [Theory]
    [MemberData(nameof(Providers))]
    public void A_provider_is_offered_exactly_the_names_its_resolver_synthesizes_without_an_operator_value(string providerName)
    {
        var provider = Describe(providerName);

        var applicable = ReservedParameterDescriptorProjector.Project(EveryReservedName, provider)
            .Where(descriptor => descriptor.ProviderApplicable)
            .Select(descriptor => descriptor.Name);

        applicable.Should().BeEquivalentTo(
            WorkloadParameterResolver.Resolve(EveryReservedName, new Dictionary<string, string?>(), provider).Keys
                .Where(name => WorkloadReservedParameters.For(EveryReservedName).Any(pair => pair.Key == name)),
            "the wizard offers what the resolver synthesizes, from the same producer");
    }

    [Fact]
    public void Without_a_provider_every_unconditional_name_of_the_producer_is_projected_with_its_type()
    {
        var projected = ReservedParameterDescriptorProjector.Project(EveryReservedName, provider: null)
            .Select(descriptor => (descriptor.Name, descriptor.Type));

        projected.Should().BeEquivalentTo(
            WorkloadReservedParameters.For(EveryReservedName)
                .Where(pair => !ReservedParameterDescriptorProjector.IsProviderConditional(pair.Key))
                .Select(pair => (pair.Key, pair.Value)));
    }

    [Theory]
    [InlineData("kubernetes", new[] { "none", "nodePort", "loadBalancer" })]
    [InlineData("docker", new[] { "none", "host" })]
    [InlineData("manual", new[] { "none" })]
    public void A_provider_is_offered_only_the_ways_it_publishes_an_external_port(string providerName, string[] choices)
    {
        var descriptor = ReservedParameterDescriptorProjector.Project(EveryReservedName, Describe(providerName))
            .Single(d => d.Name == WorkloadParameterResolver.ExternalServiceParameterName);

        descriptor.EnumValues.Should().Equal(choices);
        descriptor.Default.Should().Be("none");
        descriptor.Renderable.Should().BeTrue();
    }

    [Theory]
    [InlineData("kubernetes", true)]
    [InlineData("docker", false)]
    public void The_service_details_are_rendered_only_where_a_service_is_published(string providerName, bool rendered)
    {
        var details = ReservedParameterDescriptorProjector.Project(EveryReservedName, Describe(providerName))
            .Where(d => d.Name is WorkloadParameterResolver.LoadBalancerIpParameterName
                or WorkloadParameterResolver.ExternalTrafficPolicyParameterName
                or WorkloadParameterResolver.ServiceAnnotationsParameterName)
            .ToList();

        details.Should().HaveCount(3).And.OnlyContain(d => d.Renderable == rendered && d.ProviderApplicable == rendered);
    }

    private static WorkloadProviderDescriptor Describe(string name) => name switch
    {
        "kubernetes" => KubernetesProvider.Descriptor,
        "docker" => DockerProvider.Descriptor,
        _ => ManualProvider.Descriptor,
    };
}
