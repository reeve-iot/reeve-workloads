using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesHttpHealthProbeTests
{
    private static readonly KubernetesWorkloadRenderer Renderer = new();

    private static readonly KubernetesPatchRevalidator Revalidator = new();

    private static readonly WorkloadHealth HttpHealth = new()
    {
        Mode = WorkloadHealthMode.Http,
        Http = new WorkloadHttpProbe { Port = 8080, LivenessPath = "/healthz", ReadinessPath = "/readyz" },
    };

    [Theory]
    [InlineData(WorkloadKind.Service)]
    [InlineData(WorkloadKind.SingleNode)]
    [InlineData(WorkloadKind.PerNode)]
    public void Http_health_puts_an_http_liveness_and_readiness_probe_on_the_workload_container(WorkloadKind kind)
    {
        var container = WorkloadContainer(Renderer.Render(Spec(HttpHealth) with { Kind = kind }, Context()));

        container.LivenessProbe.HttpGet.Path.Should().Be("/healthz");
        container.LivenessProbe.HttpGet.Port.Value.Should().Be("8080");
        container.LivenessProbe.HttpGet.Scheme.Should().Be("HTTP");
        container.ReadinessProbe.HttpGet.Path.Should().Be("/readyz");
        container.ReadinessProbe.HttpGet.Port.Value.Should().Be("8080");
        container.ReadinessProbe.HttpGet.Scheme.Should().Be("HTTP");
    }

    [Fact]
    public void A_liveness_path_gets_a_startup_probe_that_holds_the_liveness_probe_off_for_five_minutes()
    {
        var container = WorkloadContainer(Renderer.Render(Spec(HttpHealth), Context()));

        container.StartupProbe.HttpGet.Path.Should().Be("/healthz");
        container.StartupProbe.HttpGet.Port.Value.Should().Be("8080");
        (container.StartupProbe.PeriodSeconds * container.StartupProbe.FailureThreshold).Should().Be(300);
        container.LivenessProbe.PeriodSeconds.Should().BeNull();
        container.LivenessProbe.FailureThreshold.Should().BeNull();
    }

    [Fact]
    public void Http_health_with_only_a_liveness_path_renders_only_a_liveness_probe()
    {
        var health = HttpHealth with { Http = HttpHealth.Http! with { ReadinessPath = null } };

        var container = WorkloadContainer(Renderer.Render(Spec(health), Context()));

        container.LivenessProbe.HttpGet.Path.Should().Be("/healthz");
        container.StartupProbe.HttpGet.Path.Should().Be("/healthz");
        container.ReadinessProbe.Should().BeNull();
    }

    [Fact]
    public void Http_health_with_only_a_readiness_path_renders_only_a_readiness_probe()
    {
        var health = HttpHealth with { Http = HttpHealth.Http! with { LivenessPath = null } };

        var container = WorkloadContainer(Renderer.Render(Spec(health), Context()));

        container.LivenessProbe.Should().BeNull();
        container.StartupProbe.Should().BeNull();
        container.ReadinessProbe.HttpGet.Path.Should().Be("/readyz");
    }

    [Fact]
    public void Container_health_renders_no_probe()
    {
        var container = WorkloadContainer(Renderer.Render(Spec(new WorkloadHealth { Mode = WorkloadHealthMode.Container }), Context()));

        container.LivenessProbe.Should().BeNull();
        container.ReadinessProbe.Should().BeNull();
    }

    [Fact]
    public void A_host_health_mode_carrying_an_http_probe_renders_no_probe_because_the_host_observes_it()
    {
        var health = HttpHealth with { Mode = new WorkloadHealthMode("host-heartbeat"), HeartbeatSeconds = 30 };

        var container = WorkloadContainer(Renderer.Render(Spec(health), Context()));

        container.LivenessProbe.Should().BeNull();
        container.ReadinessProbe.Should().BeNull();
    }

    [Fact]
    public void The_rendered_probes_are_not_a_patch_violation()
        => Revalidator.Validate(Spec(HttpHealth), Renderer.Render(Spec(HttpHealth), Context())).Should().BeEmpty();

    [Fact]
    public void A_patch_that_leaves_the_probes_alone_is_not_a_violation()
        => PatchAndValidate(Spec(HttpHealth), """[{"op":"add","path":"/spec/template/metadata/annotations/team","value":"iot"}]""")
            .Should().BeEmpty();

    [Theory]
    [InlineData("""[{"op":"replace","path":"/spec/template/spec/containers/0/readinessProbe/httpGet/path","value":"/"}]""", "alters the readiness probe")]
    [InlineData("""[{"op":"replace","path":"/spec/template/spec/containers/0/livenessProbe/httpGet/port","value":9090}]""", "alters the liveness probe")]
    [InlineData("""[{"op":"add","path":"/spec/template/spec/containers/0/livenessProbe/initialDelaySeconds","value":600}]""", "alters the liveness probe")]
    [InlineData("""[{"op":"add","path":"/spec/template/spec/containers/0/readinessProbe/exec","value":{"command":["true"]}}]""", "alters the readiness probe")]
    [InlineData("""[{"op":"remove","path":"/spec/template/spec/containers/0/livenessProbe"}]""", "removes the liveness probe")]
    [InlineData("""[{"op":"remove","path":"/spec/template/spec/containers/0/readinessProbe"}]""", "removes the readiness probe")]
    [InlineData("""[{"op":"replace","path":"/spec/template/spec/containers/0/startupProbe/failureThreshold","value":3}]""", "alters the startup probe")]
    [InlineData("""[{"op":"remove","path":"/spec/template/spec/containers/0/startupProbe"}]""", "removes the startup probe")]
    public void A_patch_that_changes_or_drops_a_rendered_probe_is_a_violation(string patch, string expected)
        => PatchAndValidate(Spec(HttpHealth), patch).Should().ContainSingle().Which.Should().Contain(expected).And.Contain("on port 8080");

    [Fact]
    public void A_startup_probe_on_a_workload_without_a_liveness_path_is_a_violation()
        => PatchAndValidate(Spec(HttpHealth with { Http = HttpHealth.Http! with { LivenessPath = null } }),
                """[{"op":"add","path":"/spec/template/spec/containers/0/startupProbe","value":{"httpGet":{"path":"/healthz","port":8080}}}]""")
            .Should().ContainSingle().Which.Should().Contain("startup probe of kind 'httpGet'");

    [Fact]
    public void A_patch_that_renames_the_workload_container_is_reported_as_a_rename()
        => PatchAndValidate(Spec(HttpHealth), """[{"op":"replace","path":"/spec/template/spec/containers/0/name","value":"other"}]""")
            .Should().Contain(v => v.Contains("patch renames the workload container 'w' to 'other'"));

    [Fact]
    public void An_init_container_carrying_the_declared_probe_is_a_violation()
    {
        var spec = Spec(HttpHealth);
        var rendered = Renderer.Render(spec, Context());
        var pod = rendered.Deployment!.Spec.Template.Spec;
        pod.InitContainers =
        [
            new V1Container
            {
                Name = "init",
                Image = spec.Image,
                ReadinessProbe = KubernetesWorkloadRenderer.RenderReadinessProbe(spec.Health),
            },
        ];

        Revalidator.Validate(spec, rendered).Should().Contain(v => v.Contains("readiness probe of kind 'httpGet' to container 'init'"));
    }

    [Fact]
    public void Probes_patched_onto_a_container_health_workload_stay_a_violation()
        => PatchAndValidate(Spec(new WorkloadHealth { Mode = WorkloadHealthMode.Container }),
                """[{"op":"add","path":"/spec/template/spec/containers/0/readinessProbe","value":{"httpGet":{"path":"/readyz","port":8080,"scheme":"HTTP"}}}]""")
            .Should().ContainSingle().Which.Should().Contain("readiness probe of kind 'httpGet'");

    private static IReadOnlyList<string> PatchAndValidate(WorkloadDesiredSpec spec, string patch)
        => Revalidator.Validate(spec, new UnsupportedPodPatchApplier().Apply(Renderer.Render(spec, Context()), patch));

    private static V1Container WorkloadContainer(RenderedKubernetesObjects rendered)
        => (rendered.Deployment?.Spec.Template.Spec ?? rendered.DaemonSet!.Spec.Template.Spec).Containers.Single();

    private static KubernetesRenderContext Context() => new() { Namespace = "reeve" };

    private static WorkloadDesiredSpec Spec(WorkloadHealth health) => new()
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
        Kind = WorkloadKind.Service,
        Health = health,
        SpecHash = "the-hash",
        Env = [new ResolvedEnvVar { Name = "REEVE_SPEC_HASH", Kind = ResolvedEnvKind.SpecHash, Value = "the-hash" }],
    };
}
