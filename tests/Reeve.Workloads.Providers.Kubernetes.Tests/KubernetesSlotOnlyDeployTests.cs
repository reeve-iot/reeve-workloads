using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesSlotOnlyDeployTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly KubernetesRenderContext Ctx = new() { Namespace = "reeve" };

    private static WorkloadManifest MediaPlane()
        => new()
        {
            Id = "media-plane",
            DisplayName = "Media plane",
            Image = new WorkloadImage { Ref = "reg/media", Digest = "sha256:" + new string('a', 64) },
            Kind = WorkloadKind.Service,
            Network = new WorkloadNetwork
            {
                Ports = [new WorkloadPort { Name = "api", Port = 8080, Protocol = "tcp", External = true }],
                Attachments = [new WorkloadNetworkAttachmentSlot { Parameter = "camerasNetwork" }],
            },
            Volumes = [new WorkloadVolume { Id = "data", MountPath = "/data", Size = "1Gi", Criticality = VolumeCriticality.Critical }],
            Parameters = [new WorkloadParameter { Name = "camerasNetwork", Type = WorkloadParameterType.NetworkAttachment }],
            Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        };

    private static RenderedKubernetesObjects Render(string? camerasNetwork, string mode = "operatorNetwork")
    {
        var manifest = MediaPlane();
        var provider = StandInProviders.Kubernetes;
        var resolved = WorkloadParameterResolver.Resolve(
            manifest,
            new Dictionary<string, string?> { ["camerasNetwork"] = camerasNetwork, ["network.mode"] = mode, ["network.externalService"] = "nodePort" },
            provider);
        var spec = WorkloadDesiredSpecFactory.Compute(
            manifest,
            new WorkloadOrchestratorSettings(),
            resolved,
            new WorkloadBootstrapContext { InstanceId = InstanceId, SecretName = "s" },
            provider,
            DefaultWorkloadResourceNamer.Instance,
            Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            "com.reeve.media-plane",
            InstanceId,
            "install-1");
        return new KubernetesWorkloadRenderer().Render(spec, Ctx);
    }

    [Fact]
    public void A_deploy_that_only_fills_the_attachment_slot_gives_the_pod_the_multus_attachment()
    {
        var rendered = Render("vlan30-media");

        var pod = rendered.Deployment!.Spec.Template;
        pod.Metadata.Annotations.Should().ContainKey(KubernetesWorkloadRenderer.NetworksAnnotationKey)
            .WhoseValue.Should().Contain("\"name\":\"vlan30-media\"").And.Contain("\"namespace\":\"reeve\"");
        pod.Spec.HostNetwork.Should().NotBe(true);
    }

    [Fact]
    public void A_filled_slot_under_the_cluster_mode_gives_the_pod_no_multus_attachment()
    {
        var rendered = Render("vlan30-media", "cluster");

        rendered.Deployment!.Spec.Template.Metadata.Annotations.Should()
            .NotContainKey(KubernetesWorkloadRenderer.NetworksAnnotationKey);
    }

    [Fact]
    public void Every_object_of_the_workload_carries_the_stable_workload_and_module_labels()
    {
        var rendered = Render("vlan30-media");

        var carriers = new Dictionary<string, IDictionary<string, string>>
        {
            ["pod template"] = rendered.Deployment!.Spec.Template.Metadata.Labels,
            ["deployment"] = rendered.Deployment.Metadata.Labels,
            ["service"] = rendered.Service!.Metadata.Labels,
            ["external service"] = rendered.ExternalService!.Metadata.Labels,
            ["persistent volume claim"] = rendered.PersistentVolumeClaims.Single().Metadata.Labels,
        };

        foreach (var (name, labels) in carriers)
        {
            labels.Should().Contain(WorkloadResourceLabels.WorkloadLabelKey, "media-plane", name);
            labels.Should().Contain(WorkloadResourceLabels.ModuleLabelKey, "com.reeve.media-plane", name);
        }
    }

    [Fact]
    public void The_stable_labels_do_not_enter_the_selectors_that_key_adoption_and_teardown()
    {
        var rendered = Render("vlan30-media");

        var expected = new Dictionary<string, string>
        {
            [WorkloadResourceLabels.InstanceLabelKey] = InstanceId.ToString("D"),
        };
        rendered.Deployment!.Spec.Selector.MatchLabels.Should().Equal(expected);
        rendered.Service!.Spec.Selector.Should().Equal(expected);
    }
}
