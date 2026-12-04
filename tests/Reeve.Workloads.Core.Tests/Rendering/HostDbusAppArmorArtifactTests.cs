using AwesomeAssertions;
using k8s;
using k8s.Models;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Rendering;
using Reeve.Workloads.Core.Rendering;
using Reeve.Workloads.Providers.Docker.Rendering;
using Reeve.Workloads.Providers.Kubernetes.Rendering;
using Xunit;
using static Reeve.Workloads.Core.Tests.Rendering.ArtifactSpecFactory;

namespace Reeve.Workloads.Core.Tests.Rendering;

public sealed class HostDbusAppArmorArtifactTests
{
    private const string Profile = "reeve-dbus-v1-org.bluez";

    private static readonly WorkloadArtifactRenderOptions Options = new();

    private static ResolvedPrivileges HostDbus(string? profile = Profile, bool privileged = false, bool devicePassthroughPrivileged = false)
        => new()
        {
            DbusHostPath = "/var/run/dbus",
            DbusDestinations = ["org.bluez"],
            DbusAppArmorProfile = profile,
            Privileged = privileged,
            DevicePassthroughPrivileged = devicePassthroughPrivileged,
        };

    private static List<string> Lines(RenderedWorkloadArtifact artifact)
        => artifact.PrimaryContent.Split('\n').Select(l => l.Trim()).ToList();

    [Fact]
    public void The_compose_service_runs_under_the_profile_and_says_to_load_it()
    {
        var artifact = new ComposeArtifactRenderer().Render(Spec(privileges: HostDbus()), Options);

        Lines(artifact).Should().Contain($"- \"apparmor={Profile}\"");
        artifact.Notes.Should().Contain(n => n.Contains(Profile) && n.Contains("apparmor_parser"));
    }

    [Fact]
    public void A_privileged_compose_service_keeps_the_runtime_choice()
    {
        var artifact = new ComposeArtifactRenderer().Render(Spec(privileges: HostDbus(privileged: true)), Options);

        Everything(artifact).Should().NotContain(Profile);
    }

    [Fact]
    public void A_compose_service_whose_device_needs_privilege_only_on_kubernetes_still_runs_under_the_profile()
    {
        var artifact = new ComposeArtifactRenderer().Render(Spec(privileges: HostDbus(devicePassthroughPrivileged: true)), Options);

        Lines(artifact).Should().Contain($"- \"apparmor={Profile}\"");
    }

    [Fact]
    public void Without_the_profile_the_compose_service_names_none()
    {
        var artifact = new ComposeArtifactRenderer().Render(Spec(privileges: HostDbus(profile: null)), Options);

        Everything(artifact).Should().NotContain("apparmor=").And.NotContain("APPARMOR");
    }

    [Fact]
    public void The_kubernetes_manifest_names_the_node_profile_on_the_container()
    {
        var artifact = new KubernetesArtifactRenderer().Render(Spec(privileges: HostDbus()), Options);

        var deployment = KubernetesYaml.LoadAllFromString(artifact.PrimaryContent).OfType<V1Deployment>().Single();
        var appArmor = deployment.Spec.Template.Spec.Containers.Single().SecurityContext.AppArmorProfile;
        appArmor.Type.Should().Be("Localhost");
        appArmor.LocalhostProfile.Should().Be(Profile);
        artifact.Notes.Should().Contain(n => n.Contains(Profile));
    }

    [Fact]
    public void A_kubernetes_container_privileged_for_its_device_gets_no_profile()
    {
        var artifact = new KubernetesArtifactRenderer().Render(Spec(privileges: HostDbus(devicePassthroughPrivileged: true)), Options);

        Everything(artifact).Should().NotContain(Profile);
    }

    [Fact]
    public void The_helm_values_carry_the_profile_in_the_security_context()
    {
        var artifact = new HelmValuesArtifactRenderer().Render(Spec(privileges: HostDbus()), Options);
        var lines = artifact.PrimaryContent.Split('\n').ToList();

        var at = lines.IndexOf("  appArmorProfile:");
        at.Should().BeGreaterThan(lines.IndexOf("securityContext:"));
        lines[at + 1].Should().Be("    type: Localhost");
        lines[at + 2].Replace("\"", string.Empty).Should().Be($"    localhostProfile: {Profile}");
        artifact.Notes.Should().Contain(n => n.Contains(Profile));
    }

    [Fact]
    public void The_apparmor_artifact_is_the_profile_the_workload_names()
    {
        var artifact = new AppArmorProfileArtifactRenderer().Render(Spec(privileges: HostDbus()), Options);

        artifact.Format.Value.Should().Be("apparmor");
        artifact.PrimaryContent.Should().Be(HostDbusAppArmorProfile.Render(["org.bluez"]));
        Lines(artifact).Should().Contain(l => l.StartsWith($"profile {Profile} ", StringComparison.Ordinal));
        artifact.Notes.Should().Contain(n => n.Contains($"/etc/apparmor.d/{Profile}"));
    }

    [Fact]
    public void A_workload_without_a_profile_gets_an_apparmor_artifact_with_nothing_to_load()
    {
        var artifact = new AppArmorProfileArtifactRenderer().Render(Spec(), Options);

        Lines(artifact).Should().OnlyContain(l => l.Length == 0 || l.StartsWith('#'));
        artifact.Notes.Should().BeEmpty();
    }
}
