using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesObjectClientDiscoveryWireTests
{
    private const string Ns = "reeve";
    private const string Deployments = "/apis/apps/v1/namespaces/reeve/deployments";
    private const string DaemonSets = "/apis/apps/v1/namespaces/reeve/daemonsets";
    private const string Services = "/api/v1/namespaces/reeve/services";
    private const string Secrets = "/api/v1/namespaces/reeve/secrets";
    private const string Claims = "/api/v1/namespaces/reeve/persistentvolumeclaims";
    private const string Nads = "/apis/k8s.cni.cncf.io/v1/namespaces/reeve/network-attachment-definitions";

    private readonly RecordingObjectClientLogger _logger = new();

    private KubernetesObjectClient NewClient() => new(_logger);

    [Fact]
    public async Task Adoptable_resources_are_projected_kind_by_kind_in_list_order()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(
                """{"metadata":{"name":"d1","labels":{"a":"1"},"annotations":{"n":"x"}},"spec":{"selector":{},"template":{"spec":{"containers":[{"name":"c","image":"img:1"},{"name":"c2","image":"img:2"}]}}}}""",
                """{"metadata":{"name":"d2"},"spec":{"selector":{},"template":{"spec":{"containers":[]}}}}"""))
            .Get(DaemonSets, RecordingKubernetesApi.List(
                """{"metadata":{"name":"ds1"},"spec":{"selector":{},"template":{"spec":{"containers":[{"name":"c","image":"ds:1"}]}}}}"""))
            .Get(Services, RecordingKubernetesApi.List("""{"metadata":{"name":"s1","labels":{"b":"2"}}}"""))
            .Get(Claims, RecordingKubernetesApi.List(
                """{"metadata":{}}""",
                """{"metadata":{"name":"p2","deletionTimestamp":"2026-01-01T00:00:00Z"},"spec":{"resources":{"requests":{"storage":"1Gi"}}}}"""));

        var resources = await NewClient().ListAdoptableAsync(api.Client(), Ns, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/apps/v1/namespaces/reeve/deployments?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            "GET /apis/apps/v1/namespaces/reeve/daemonsets?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            "GET /api/v1/namespaces/reeve/services?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            "GET /api/v1/namespaces/reeve/persistentvolumeclaims?labelSelector=reeve-iot.dev/workload-instance&watch=false");
        resources.Should().HaveCount(6);
        resources[0].Should().BeEquivalentTo(new AdoptableResource
        {
            Kind = AdoptableResourceKind.Deployment,
            Name = "d1",
            Image = "img:1",
            Labels = new Dictionary<string, string> { ["a"] = "1" },
            Annotations = new Dictionary<string, string> { ["n"] = "x" },
        });
        resources[1].Should().BeEquivalentTo(new AdoptableResource
        {
            Kind = AdoptableResourceKind.Deployment,
            Name = "d2",
            Image = null,
            Labels = new Dictionary<string, string>(),
            Annotations = new Dictionary<string, string>(),
        });
        resources[2].Kind.Should().Be(AdoptableResourceKind.DaemonSet);
        resources[2].Image.Should().Be("ds:1");
        resources[3].Kind.Should().Be(AdoptableResourceKind.Service);
        resources[3].Image.Should().BeNull();
        resources[3].Labels.Should().Equal(new Dictionary<string, string> { ["b"] = "2" });
        resources[4].Kind.Should().Be(AdoptableResourceKind.PersistentVolumeClaim);
        resources[4].Name.Should().BeEmpty();
        resources[4].StorageRequest.Should().BeNull();
        resources[4].IsBeingDeleted.Should().BeFalse();
        resources[5].StorageRequest.Should().Be("1Gi");
        resources[5].IsBeingDeleted.Should().BeTrue();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_adoptable_listing_reports_none_and_logs_it()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Fail(HttpMethod.Get, DaemonSets, HttpStatusCode.Forbidden);

        var resources = await NewClient().ListAdoptableAsync(api.Client(), Ns, CancellationToken.None);

        resources.Should().BeEmpty();
        api.Requests.Should().HaveCount(2);
        _logger.Lines.Should().Equal(
            "Debug 1505959244/AdoptableResourceListFailed: Listing adoptable resources in reeve failed; reporting none. <HttpOperationException>");
    }

    [Fact]
    public async Task Ready_nodes_are_read_with_one_unfiltered_node_list()
    {
        var api = new RecordingKubernetesApi()
            .Get("/api/v1/nodes", RecordingKubernetesApi.List(
                """{"metadata":{"name":"n1","labels":{"zone":"a"}},"status":{"conditions":[{"type":"Ready","status":"True"}]}}""",
                """{"metadata":{"name":"n2"},"status":{"conditions":[{"type":"Ready","status":"True"}]}}""",
                """{"metadata":{"name":"n3"},"spec":{"taints":[{"key":"k","effect":"NoExecute"}]},"status":{"conditions":[{"type":"Ready","status":"True"}]}}""",
                """{"metadata":{"name":"n4"},"status":{"conditions":[{"type":"Ready","status":"False"}]}}""",
                """{"metadata":{"name":"n5"},"spec":{"unschedulable":true},"status":{"conditions":[{"type":"Ready","status":"True"}]}}""",
                """{"metadata":{"name":"n6"}}"""));

        var partition = await NewClient().ListReadyNodesAsync(
            api.Client(), new Dictionary<string, string> { ["zone"] = "a" }, CancellationToken.None);

        api.RequestLines.Should().Equal("GET /api/v1/nodes?watch=false");
        partition.Matching.Should().Equal("n1");
        partition.Excluded.Should().Equal("n2");
    }

    [Fact]
    public async Task Network_attachments_are_read_from_the_multus_group_and_unnamed_items_are_skipped()
    {
        var api = new RecordingKubernetesApi()
            .Get(Nads, """{"items":[{"metadata":{"name":"lan"}},{"metadata":{"name":"  "}},{"metadata":{}},"text",{"metadata":{"name":"iot"}}]}""");

        var result = await NewClient().ListNetworkAttachmentDefinitionsAsync(api.Client(), Ns, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/k8s.cni.cncf.io/v1/namespaces/reeve/network-attachment-definitions?watch=false");
        result.Items.Should().Equal(
            new KubernetesNetworkAttachment { Name = "lan" },
            new KubernetesNetworkAttachment { Name = "iot" });
        result.UnavailableReason.Should().BeNull();
    }

    [Theory]
    [InlineData(404, "Debug 1809237700/NetworkAttachmentCrdNotFound: NetworkAttachmentDefinition CRD not found; reporting multus-not-installed. <HttpOperationException>", "multus-not-installed")]
    [InlineData(403, "Debug 1713860154/NetworkAttachmentReadRejected: NetworkAttachmentDefinition read in reeve was rejected; reporting forbidden. <HttpOperationException>", "forbidden")]
    [InlineData(500, "Debug 1739194417/NetworkAttachmentReadFailed: NetworkAttachmentDefinition read in reeve failed; reporting provider-unavailable. <HttpOperationException>", "provider-unavailable")]
    public async Task A_refused_network_attachment_read_is_logged_with_its_reason(int status, string line, string reason)
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Get, Nads, (HttpStatusCode)status);

        var result = await NewClient().ListNetworkAttachmentDefinitionsAsync(api.Client(), Ns, CancellationToken.None);

        result.UnavailableReason.Should().Be(reason);
        _logger.Lines.Should().Equal(line);
    }

    [Fact]
    public async Task An_unreadable_network_attachment_listing_is_logged()
    {
        var api = new RecordingKubernetesApi().Get(Nads, """{"kind":"Other"}""");

        var result = await NewClient().ListNetworkAttachmentDefinitionsAsync(api.Client(), Ns, CancellationToken.None);

        result.UnavailableReason.Should().Be(KubernetesNetworkAttachmentUnavailableReasons.ProviderUnavailable);
        _logger.Lines.Should().Equal(
            "Debug 1862301883/NetworkAttachmentListingUnreadable: NetworkAttachmentDefinition listing in reeve had no readable items; reporting provider-unavailable.");
    }

    [Fact]
    public async Task A_live_deployment_manifest_is_stripped_of_server_state_for_a_handover_apply()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments + "/web", """
                {"kind":"Deployment","apiVersion":"apps/v1",
                 "metadata":{"name":"web","namespace":"reeve","uid":"u","resourceVersion":"9","generation":3,
                   "creationTimestamp":"2026-01-01T00:00:00Z","selfLink":"/x","managedFields":[{"manager":"m"}],
                   "labels":{"a":"1"},"annotations":{"n":"x"}},
                 "spec":{"replicas":2,"selector":{"matchLabels":{"a":"1"}},"template":{"metadata":{"labels":{"a":"1"}},"spec":{"containers":[{"name":"c","image":"img"}]}}},
                 "status":{"replicas":2}}
                """);

        var manifest = await NewClient().ReadObjectManifestAsync(api.Client(), Ns, KubernetesObjectKind.Deployment, "web", CancellationToken.None);

        api.RequestLines.Should().Equal("GET /apis/apps/v1/namespaces/reeve/deployments/web");
        manifest.Should().Be(
            """{"apiVersion":"apps/v1","kind":"Deployment","metadata":{"annotations":{"n":"x"},"labels":{"a":"1"},"name":"web","namespace":"reeve"},"spec":{"replicas":2,"selector":{"matchLabels":{"a":"1"}},"template":{"metadata":{"labels":{"a":"1"}},"spec":{"containers":[{"image":"img","name":"c"}]}}}}""");
    }

    [Theory]
    [InlineData("DaemonSet", "/apis/apps/v1/namespaces/reeve/daemonsets/obj", """{"apiVersion":"apps/v1","kind":"DaemonSet","metadata":{"name":"obj"}}""")]
    [InlineData("Service", "/api/v1/namespaces/reeve/services/obj", """{"apiVersion":"v1","kind":"Service","metadata":{"name":"obj"}}""")]
    [InlineData("Secret", "/api/v1/namespaces/reeve/secrets/obj", """{"apiVersion":"v1","kind":"Secret","metadata":{"name":"obj"}}""")]
    [InlineData("PersistentVolumeClaim", "/api/v1/namespaces/reeve/persistentvolumeclaims/obj", """{"apiVersion":"v1","kind":"PersistentVolumeClaim","metadata":{"name":"obj"}}""")]
    public async Task Each_adoptable_kind_is_read_from_its_own_endpoint(string kind, string path, string expected)
    {
        var api = new RecordingKubernetesApi().Get(path, """{"metadata":{"name":"obj","uid":"u"}}""");

        var manifest = await NewClient().ReadObjectManifestAsync(api.Client(), Ns, Enum.Parse<KubernetesObjectKind>(kind), "obj", CancellationToken.None);

        api.RequestLines.Should().Equal($"GET {path}");
        manifest.Should().Be(expected);
    }

    [Fact]
    public async Task A_job_manifest_is_never_read()
    {
        var api = new RecordingKubernetesApi();

        var manifest = await NewClient().ReadObjectManifestAsync(api.Client(), Ns, KubernetesObjectKind.Job, "obj", CancellationToken.None);

        manifest.Should().BeNull();
        api.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_object_has_no_manifest_and_is_not_logged()
    {
        var api = new RecordingKubernetesApi();

        var manifest = await NewClient().ReadObjectManifestAsync(api.Client(), Ns, KubernetesObjectKind.Secret, "obj", CancellationToken.None);

        manifest.Should().BeNull();
        api.RequestLines.Should().Equal("GET /api/v1/namespaces/reeve/secrets/obj");
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_manifest_read_has_no_manifest_and_is_logged()
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Get, Secrets + "/obj", HttpStatusCode.Forbidden);

        var manifest = await NewClient().ReadObjectManifestAsync(api.Client(), Ns, KubernetesObjectKind.Secret, "obj", CancellationToken.None);

        manifest.Should().BeNull();
        _logger.Lines.Should().Equal(
            "Debug 1165659840/OwnershipHandoverReadFailed: Reading Secret obj in reeve for ownership handover failed; reporting no body. <HttpOperationException>");
    }

    [Fact]
    public async Task A_cancelled_manifest_read_propagates()
    {
        using var cts = new CancellationTokenSource();
        var api = new RecordingKubernetesApi().On(HttpMethod.Get, Secrets + "/obj", () =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var act = () => NewClient().ReadObjectManifestAsync(api.Client(), Ns, KubernetesObjectKind.Secret, "obj", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }
}
