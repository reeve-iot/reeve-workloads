using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Core.Network;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Providers.Docker;
using Reeve.Workloads.Providers.Kubernetes;
using Reeve.Workloads.Providers.Manual;

namespace Reeve.Workloads.Core.Tests.Network;

public sealed class ReservedParameterDescriptorProjectorReplicasTests
{
    private static WorkloadManifest Service() => DeploymentManifestBuilder.Workload() with { Kind = WorkloadKind.Service };

    [Fact]
    public void Kubernetes_and_manual_project_a_renderable_integer_defaulting_to_one()
    {
        foreach (var provider in new[] { KubernetesProvider.Descriptor, ManualProvider.Descriptor })
        {
            var descriptor = ReservedParameterDescriptorProjector.Project(Service(), provider)
                .Should().ContainSingle(x => x.Name == "workload.replicas").Subject;
            descriptor.Default.Should().Be("1");
            descriptor.Type.Should().Be(WorkloadParameterType.Integer);
            descriptor.Hint.Should().Contain("20");
            descriptor.ProviderApplicable.Should().BeTrue();
            descriptor.Renderable.Should().BeTrue();
        }
    }

    [Fact]
    public void Docker_projects_it_neither_applicable_nor_renderable()
    {
        var descriptor = ReservedParameterDescriptorProjector.Project(Service(), DockerProvider.Descriptor)
            .Should().ContainSingle(x => x.Name == "workload.replicas").Subject;
        descriptor.ProviderApplicable.Should().BeFalse();
        descriptor.Renderable.Should().BeFalse();
    }

    [Fact]
    public void A_workload_that_is_not_a_service_is_not_offered_replicas()
        => ReservedParameterDescriptorProjector.Project(
                DeploymentManifestBuilder.Workload() with { Kind = WorkloadKind.PerNode }, KubernetesProvider.Descriptor)
            .Should().NotContain(x => x.Name == "workload.replicas");

    [Fact]
    public void The_name_is_provider_conditional()
        => ReservedParameterDescriptorProjector.IsProviderConditional("workload.replicas").Should().BeTrue();
}
