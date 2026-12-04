using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Core.Network;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Providers.Docker;
using Reeve.Workloads.Providers.Kubernetes;
using Reeve.Workloads.Providers.Manual;

namespace Reeve.Workloads.Core.Tests.Network;

public sealed class ReservedParameterDescriptorProjectorAppArmorProfileTests
{
    [Fact]
    public void Docker_and_kubernetes_offer_an_empty_text_field()
    {
        foreach (var provider in new[] { DockerProvider.Descriptor, KubernetesProvider.Descriptor })
        {
            var descriptor = ReservedParameterDescriptorProjector.Project(DeploymentManifestBuilder.Workload(), provider)
                .Should().ContainSingle(x => x.Name == "security.appArmorProfile").Subject;
            descriptor.Type.Should().Be(WorkloadParameterType.Text);
            descriptor.Default.Should().BeNull();
            descriptor.Hint.Should().NotBeNullOrWhiteSpace();
            descriptor.ProviderApplicable.Should().BeTrue();
            descriptor.Renderable.Should().BeTrue();
        }
    }

    [Fact]
    public void Manual_projects_it_neither_applicable_nor_renderable()
    {
        var descriptor = ReservedParameterDescriptorProjector.Project(DeploymentManifestBuilder.Workload(), ManualProvider.Descriptor)
            .Should().ContainSingle(x => x.Name == "security.appArmorProfile").Subject;
        descriptor.ProviderApplicable.Should().BeFalse();
        descriptor.Renderable.Should().BeFalse();
    }

    [Fact]
    public void No_provider_omits_it_and_the_name_is_provider_conditional()
    {
        ReservedParameterDescriptorProjector.Project(DeploymentManifestBuilder.Workload(), provider: null)
            .Should().NotContain(x => x.Name == "security.appArmorProfile");
        ReservedParameterDescriptorProjector.IsProviderConditional("security.appArmorProfile").Should().BeTrue();
    }
}
