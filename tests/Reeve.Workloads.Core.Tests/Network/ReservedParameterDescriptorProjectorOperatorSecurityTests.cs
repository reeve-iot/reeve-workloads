using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Core.Network;
using Reeve.Workloads.DeploymentFixtures;
using Reeve.Workloads.Providers.Docker;
using Reeve.Workloads.Providers.Kubernetes;
using Reeve.Workloads.Providers.Manual;

namespace Reeve.Workloads.Core.Tests.Network;

public sealed class ReservedParameterDescriptorProjectorOperatorSecurityTests
{
    public static TheoryData<string, WorkloadParameterType> Names => new()
    {
        { "security.runAsUser", WorkloadParameterType.Integer },
        { "security.runAsGroup", WorkloadParameterType.Integer },
        { "security.fsGroup", WorkloadParameterType.Integer },
        { "security.readOnlyRootFilesystem", WorkloadParameterType.Boolean },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void Every_provider_offers_the_setting_in_the_form_with_a_hint(string name, WorkloadParameterType type)
    {
        foreach (var provider in new WorkloadProviderDescriptor[] { DockerProvider.Descriptor, KubernetesProvider.Descriptor, ManualProvider.Descriptor })
        {
            var descriptor = ReservedParameterDescriptorProjector.Project(DeploymentManifestBuilder.Workload(), provider)
                .Should().ContainSingle(x => x.Name == name).Subject;
            descriptor.Type.Should().Be(type);
            descriptor.Hint.Should().NotBeNullOrWhiteSpace();
            descriptor.ProviderApplicable.Should().BeTrue();
            descriptor.Renderable.Should().BeTrue();
        }
    }

    [Fact]
    public void The_form_offers_the_manifests_suggestions_and_a_writable_root_by_default()
    {
        var workload = DeploymentManifestBuilder.Workload(privileges: new WorkloadPrivileges { RunAsRoot = true, FsGroup = 1000 });

        var descriptors = ReservedParameterDescriptorProjector.Project(workload, DockerProvider.Descriptor)
            .ToDictionary(x => x.Name, x => x.Default, StringComparer.Ordinal);

        descriptors["security.runAsUser"].Should().Be("0");
        descriptors["security.fsGroup"].Should().Be("1000");
        descriptors["security.runAsGroup"].Should().BeNull();
        descriptors["security.readOnlyRootFilesystem"].Should().Be("false");
    }
}
