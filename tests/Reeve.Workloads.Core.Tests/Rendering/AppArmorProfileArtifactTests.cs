using AwesomeAssertions;
using k8s;
using k8s.Models;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Rendering;
using Reeve.Workloads.Providers.Docker.Rendering;
using Reeve.Workloads.Providers.Kubernetes.Rendering;
using Xunit;
using static Reeve.Workloads.Core.Tests.Rendering.ArtifactSpecFactory;

namespace Reeve.Workloads.Core.Tests.Rendering;

public sealed class AppArmorProfileArtifactTests
{
    private const string Profile = "reeve-bluetooth";

    private static readonly WorkloadArtifactRenderOptions Options = new();

    private static WorkloadDesiredSpec Pinned(ResolvedPrivileges? privileges = null)
        => Spec(privileges: privileges) with { AppArmorProfile = Profile };

    private static List<string> Lines(RenderedWorkloadArtifact artifact)
        => artifact.PrimaryContent.Split('\n').Select(l => l.Trim().Replace("\"", string.Empty)).ToList();

    [Fact]
    public void The_compose_service_names_the_pinned_profile()
        => Lines(new ComposeArtifactRenderer().Render(Pinned(), Options)).Should().Contain($"- apparmor={Profile}");

    [Fact]
    public void Without_a_pinned_profile_the_compose_service_names_none()
        => new ComposeArtifactRenderer().Render(Spec(), Options).PrimaryContent.Should().NotContain("apparmor");

    [Fact]
    public void The_kubernetes_manifest_names_the_node_profile_on_the_container()
    {
        var artifact = new KubernetesArtifactRenderer().Render(Pinned(), Options);

        var deployment = KubernetesYaml.LoadAllFromString(artifact.PrimaryContent).OfType<V1Deployment>().Single();
        var appArmor = deployment.Spec.Template.Spec.Containers.Single().SecurityContext.AppArmorProfile;
        appArmor.Type.Should().Be("Localhost");
        appArmor.LocalhostProfile.Should().Be(Profile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_helm_values_carry_the_profile_in_the_security_context(bool withPrivileges)
    {
        var spec = Pinned(withPrivileges ? new ResolvedPrivileges { DbusHostPath = "/var/run/dbus" } : null);
        var lines = new HelmValuesArtifactRenderer().Render(spec, Options).PrimaryContent.Split('\n').ToList();

        var at = lines.IndexOf("  appArmorProfile:");
        at.Should().BeGreaterThan(lines.IndexOf("securityContext:")).And.BeGreaterThan(0);
        lines[at + 1].Should().Be("    type: Localhost");
        lines[at + 2].Replace("\"", string.Empty).Should().Be($"    localhostProfile: {Profile}");
    }

    [Fact]
    public void Without_a_pinned_profile_the_helm_values_name_none()
        => new HelmValuesArtifactRenderer().Render(Spec(), Options).PrimaryContent.Should().NotContain("appArmorProfile");
}
