using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesHostDbusAppArmorTests
{
    private const string Profile = "reeve-dbus-v1-org.bluez";

    private static readonly KubernetesRenderContext Ctx = new() { Namespace = "reeve" };

    private static ResolvedPrivileges HostDbus(string? profile = Profile, IReadOnlyList<string>? devicePaths = null)
        => new()
        {
            DbusHostPath = "/var/run/dbus",
            DbusDestinations = ["org.bluez"],
            DbusAppArmorProfile = profile,
            DevicePaths = devicePaths ?? [],
            DevicePassthroughPrivileged = devicePaths is { Count: > 0 },
        };

    private static WorkloadDesiredSpec Spec(ResolvedPrivileges? privileges) => new()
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

    [Fact]
    public void A_hostDbus_container_runs_under_its_node_profile_and_keeps_the_baseline()
    {
        var sc = PodOf(Rendered(Spec(HostDbus()))).Containers.Single().SecurityContext;

        sc.AppArmorProfile.Type.Should().Be("Localhost");
        sc.AppArmorProfile.LocalhostProfile.Should().Be(Profile);
        sc.SeccompProfile.Type.Should().Be("RuntimeDefault");
        sc.AllowPrivilegeEscalation.Should().BeFalse();
        sc.Capabilities.Drop.Should().Equal("ALL");
        PodOf(Rendered(Spec(HostDbus()))).SecurityContext?.AppArmorProfile.Should().BeNull();
    }

    [Fact]
    public void A_container_privileged_for_its_device_gets_no_profile()
    {
        var sc = PodOf(Rendered(Spec(HostDbus(devicePaths: ["/dev/ttyUSB0"])))).Containers.Single().SecurityContext;

        sc.Privileged.Should().BeTrue();
        sc.AppArmorProfile.Should().BeNull();
    }

    [Fact]
    public void A_hostDbus_container_with_the_switch_off_keeps_the_runtime_default()
        => PodOf(Rendered(Spec(HostDbus(profile: null)))).Containers.Single().SecurityContext.AppArmorProfile.Should().BeNull();

    [Fact]
    public void The_renderers_own_profile_is_not_a_violation()
        => new KubernetesPatchRevalidator().Validate(Spec(HostDbus()), Rendered(Spec(HostDbus()))).Should().BeEmpty();

    [Fact]
    public void A_patch_back_to_the_runtime_default_is_not_a_violation()
        => Violations(Spec(HostDbus()), pod => pod.Containers[0].SecurityContext.AppArmorProfile = new V1AppArmorProfile { Type = "RuntimeDefault" })
            .Should().BeEmpty();

    [Fact]
    public void A_patch_that_swaps_the_profile_for_another_node_profile_is_a_violation()
        => Violations(Spec(HostDbus()), pod => pod.Containers[0].SecurityContext.AppArmorProfile =
                new V1AppArmorProfile { Type = "Localhost", LocalhostProfile = "some-unconfined-app" })
            .Should().ContainSingle().Which.Should().Contain("some-unconfined-app").And.Contain(Profile);

    [Fact]
    public void A_patch_that_names_a_node_profile_on_a_workload_without_one_is_a_violation()
        => Violations(Spec(privileges: null), pod => pod.Containers[0].SecurityContext.AppArmorProfile =
                new V1AppArmorProfile { Type = "Localhost", LocalhostProfile = Profile })
            .Should().ContainSingle().Which.Should().Contain("appArmorProfile").And.Contain("renders none");

    [Fact]
    public void A_pod_level_node_profile_is_held_to_the_same_rule()
        => Violations(Spec(HostDbus()), pod => pod.SecurityContext = new V1PodSecurityContext
            {
                AppArmorProfile = new V1AppArmorProfile { Type = "Localhost", LocalhostProfile = "some-unconfined-app" },
            })
            .Should().ContainSingle().Which.Should().Contain("pod");

    [Fact]
    public void The_preflight_names_the_profile_to_load()
    {
        var check = Preflight(Spec(HostDbus())).Checks.Single(c => c.Id == "hostdbus-apparmor");

        check.Passed.Should().BeTrue();
        check.Severity.Should().Be(PreflightSeverity.Info);
        check.Message.Should().Contain(Profile).And.Contain("security.hostDbusAppArmor");
    }

    [Fact]
    public void The_preflight_says_when_the_profile_is_switched_off()
        => Preflight(Spec(HostDbus(profile: null))).Checks.Single(c => c.Id == "hostdbus-apparmor")
            .Message.Should().Contain("turned off").And.NotContain(Profile);

    [Fact]
    public void The_preflight_says_nothing_for_a_workload_without_host_dbus()
        => Preflight(Spec(privileges: null)).Checks.Should().NotContain(c => c.Id == "hostdbus-apparmor");

    private static WorkloadPreflightResult Preflight(WorkloadDesiredSpec spec)
        => new KubernetesWorkloadPreflightChecker().Check(
            spec,
            new KubernetesProviderSettings(),
            new KubernetesClusterInspection
            {
                ApiReachable = true,
                Nodes = new List<ClusterNodeInfo>(),
                NodesAvailable = true,
                NamespacePsaLabels = new Dictionary<string, string>(),
                NamespacePsaAvailable = true,
                StorageClasses = new List<ClusterStorageClassInfo>(),
                StorageClassesAvailable = true,
                ResourceQuotaAvailable = true,
            });
}
