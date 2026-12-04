using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesAppArmorProfileTests
{
    private const string Profile = "reeve-bluetooth";

    private static readonly KubernetesRenderContext Ctx = new() { Namespace = "reeve" };

    private static WorkloadDesiredSpec Spec(string? appArmorProfile, ResolvedPrivileges? privileges = null) => new()
    {
        GroupInstanceId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        GroupId = "mod",
        WorkloadId = "w",
        InstanceId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Inst8 = "abcd1234",
        Provider = KubernetesProvider.Id,
        ResourceName = "res",
        SecretName = "res-secret",
        Labels = new Dictionary<string, string>(),
        Image = "reg/img@sha256:" + new string('a', 64),
        Kind = WorkloadKind.SingleNode,
        Privileges = privileges,
        AppArmorProfile = appArmorProfile,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "the-hash",
    };

    private static RenderedKubernetesObjects Rendered(WorkloadDesiredSpec spec)
        => new KubernetesWorkloadRenderer().Render(spec, Ctx);

    private static V1PodSpec PodOf(RenderedKubernetesObjects rendered)
        => rendered.Deployment?.Spec?.Template?.Spec ?? rendered.DaemonSet!.Spec.Template.Spec;

    private static IReadOnlyList<string> Violations(WorkloadDesiredSpec spec, Action<V1PodSpec> patch)
    {
        var rendered = Rendered(spec);
        patch(PodOf(rendered));
        return new KubernetesPatchRevalidator().Validate(spec, rendered);
    }

    private static V1AppArmorProfile Localhost(string name) => new() { Type = "Localhost", LocalhostProfile = name };

    [Fact]
    public void A_pinned_profile_is_set_on_the_container_and_the_baseline_stays()
    {
        var pod = PodOf(Rendered(Spec(Profile)));
        var sc = pod.Containers.Single().SecurityContext;

        sc.AppArmorProfile.Type.Should().Be("Localhost");
        sc.AppArmorProfile.LocalhostProfile.Should().Be(Profile);
        sc.SeccompProfile.Type.Should().Be("RuntimeDefault");
        sc.AllowPrivilegeEscalation.Should().BeFalse();
        sc.Capabilities.Drop.Should().Equal("ALL");
        pod.SecurityContext?.AppArmorProfile.Should().BeNull();
    }

    [Fact]
    public void Without_a_pinned_profile_the_runtime_chooses()
        => PodOf(Rendered(Spec(null, new ResolvedPrivileges { DbusHostPath = "/var/run/dbus" })))
            .Containers.Single().SecurityContext.AppArmorProfile.Should().BeNull();

    [Fact]
    public void The_pinned_profile_is_not_a_violation()
        => new KubernetesPatchRevalidator().Validate(Spec(Profile), Rendered(Spec(Profile))).Should().BeEmpty();

    [Fact]
    public void A_patch_back_to_the_runtime_default_is_not_a_violation()
        => Violations(Spec(Profile), pod => pod.Containers[0].SecurityContext.AppArmorProfile = new V1AppArmorProfile { Type = "RuntimeDefault" })
            .Should().BeEmpty();

    [Fact]
    public void A_patch_that_swaps_the_pinned_profile_for_another_is_a_violation()
        => Violations(Spec(Profile), pod => pod.Containers[0].SecurityContext.AppArmorProfile = Localhost("some-unconfined-app"))
            .Should().ContainSingle().Which.Should().Contain("some-unconfined-app").And.Contain("security.appArmorProfile");

    [Fact]
    public void A_patch_that_names_a_node_profile_the_operator_did_not_pin_is_a_violation()
        => Violations(Spec(null), pod => pod.Containers[0].SecurityContext.AppArmorProfile = Localhost(Profile))
            .Should().ContainSingle().Which.Should().Contain(Profile);

    [Fact]
    public void A_patch_that_names_a_node_profile_without_a_name_is_a_violation()
        => Violations(Spec(null), pod => pod.Containers[0].SecurityContext.AppArmorProfile = new V1AppArmorProfile { Type = "Localhost" })
            .Should().ContainSingle().Which.Should().Contain("appArmorProfile");

    [Fact]
    public void The_preflight_names_the_profile()
        => Preflight(Spec(Profile), new Version(1, 31)).Checks.Single(c => c.Id == "apparmor-profile")
            .Should().Match<PreflightCheck>(c => c.Passed && c.Message.Contains(Profile));

    [Fact]
    public void The_preflight_warns_on_a_cluster_that_drops_the_field()
    {
        var check = Preflight(Spec(Profile), new Version(1, 29)).Checks.Single(c => c.Id == "apparmor-profile");

        check.Passed.Should().BeFalse();
        check.Severity.Should().Be(PreflightSeverity.Warning);
        check.Message.Should().Contain("1.29");
    }

    [Fact]
    public void The_preflight_says_nothing_without_a_profile()
        => Preflight(Spec(null), new Version(1, 31)).Checks.Should().NotContain(c => c.Id == "apparmor-profile");

    private static WorkloadPreflightResult Preflight(WorkloadDesiredSpec spec, Version serverVersion)
        => new KubernetesWorkloadPreflightChecker().Check(
            spec,
            new KubernetesProviderSettings(),
            new KubernetesClusterInspection
            {
                ApiReachable = true,
                ServerVersion = serverVersion,
                Nodes = new List<ClusterNodeInfo>(),
                NodesAvailable = true,
                NamespacePsaLabels = new Dictionary<string, string>(),
                NamespacePsaAvailable = true,
                StorageClasses = new List<ClusterStorageClassInfo>(),
                StorageClassesAvailable = true,
                ResourceQuotaAvailable = true,
            });

    [Fact]
    public void A_pod_level_node_profile_is_held_to_the_same_rule()
        => Violations(Spec(Profile), pod => pod.SecurityContext = new V1PodSecurityContext { AppArmorProfile = Localhost("some-unconfined-app") })
            .Should().ContainSingle().Which.Should().Contain("pod");
}
