using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesObjectClientLifecycleWireTests
{
    private const string Ns = "reeve";
    private const string Deployments = "/apis/apps/v1/namespaces/reeve/deployments";
    private const string DaemonSets = "/apis/apps/v1/namespaces/reeve/daemonsets";
    private const string Jobs = "/apis/batch/v1/namespaces/reeve/jobs";
    private const string Services = "/api/v1/namespaces/reeve/services";
    private const string Secrets = "/api/v1/namespaces/reeve/secrets";
    private const string Claims = "/api/v1/namespaces/reeve/persistentvolumeclaims";

    private static readonly Dictionary<string, string> Selector = new()
    {
        ["reeve-iot.dev/workload-instance"] = "11111111-1111-1111-1111-111111111111",
        ["app"] = "matter",
    };

    private readonly RecordingObjectClientLogger _logger = new();

    private KubernetesObjectClient NewClient() => new(_logger);

    private static string Named(string name, string extra = "") =>
        $$"""{"metadata":{"name":"{{name}}"}{{extra}}}""";

    private static RecordingKubernetesApi EveryKindListed() => new RecordingKubernetesApi()
        .Get(Deployments, RecordingKubernetesApi.List(Named("d1")))
        .Get(DaemonSets, RecordingKubernetesApi.List(Named("ds1")))
        .Get(Jobs, RecordingKubernetesApi.List(Named("j1"), Named("j2")))
        .Get(Services, RecordingKubernetesApi.List(Named("s1")))
        .Get(Secrets, RecordingKubernetesApi.List(Named("sec1")))
        .Get(Claims, RecordingKubernetesApi.List(Named("c1")))
        .On(HttpMethod.Delete, Deployments + "/d1", HttpStatusCode.OK, "{}")
        .On(HttpMethod.Delete, DaemonSets + "/ds1", HttpStatusCode.OK, "{}")
        .On(HttpMethod.Delete, Jobs + "/j1", HttpStatusCode.OK, "{}")
        .Fail(HttpMethod.Delete, Jobs + "/j2", HttpStatusCode.NotFound)
        .On(HttpMethod.Delete, Services + "/s1", HttpStatusCode.OK, "{}")
        .On(HttpMethod.Delete, Secrets + "/sec1", HttpStatusCode.OK, "{}")
        .On(HttpMethod.Delete, Claims + "/c1", HttpStatusCode.OK, "{}");

    [Fact]
    public async Task Deleting_a_workload_lists_and_deletes_every_kind_in_order_and_skips_a_vanished_object()
    {
        var api = EveryKindListed();

        await NewClient().DeleteWorkloadByLabelAsync(api.Client(), Ns, Selector, retainPvc: false, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/apps/v1/namespaces/reeve/deployments?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /apis/apps/v1/namespaces/reeve/deployments/d1",
            "GET /apis/apps/v1/namespaces/reeve/daemonsets?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /apis/apps/v1/namespaces/reeve/daemonsets/ds1",
            "GET /apis/batch/v1/namespaces/reeve/jobs?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /apis/batch/v1/namespaces/reeve/jobs/j1?propagationPolicy=Background",
            "DELETE /apis/batch/v1/namespaces/reeve/jobs/j2?propagationPolicy=Background",
            "GET /api/v1/namespaces/reeve/services?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /api/v1/namespaces/reeve/services/s1",
            "GET /api/v1/namespaces/reeve/secrets?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /api/v1/namespaces/reeve/secrets/sec1",
            "GET /api/v1/namespaces/reeve/persistentvolumeclaims?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /api/v1/namespaces/reeve/persistentvolumeclaims/c1");
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_a_workload_that_retains_its_volume_never_lists_the_claims()
    {
        var api = EveryKindListed();

        await NewClient().DeleteWorkloadByLabelAsync(api.Client(), Ns, Selector, retainPvc: true, CancellationToken.None);

        api.RequestLines.Should().NotContain(line => line.Contains("persistentvolumeclaims", StringComparison.Ordinal));
        api.RequestLines.Should().HaveCount(11);
    }

    [Fact]
    public async Task A_failed_delete_stops_the_teardown_with_the_api_error()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Named("d1")))
            .Fail(HttpMethod.Delete, Deployments + "/d1", HttpStatusCode.Forbidden);

        var act = () => NewClient().DeleteWorkloadByLabelAsync(api.Client(), Ns, Selector, retainPvc: false, CancellationToken.None);

        await act.Should().ThrowAsync<k8s.Autorest.HttpOperationException>();
        api.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Pruning_services_deletes_only_the_instances_services_the_render_no_longer_names()
    {
        var api = new RecordingKubernetesApi()
            .Get(Services, RecordingKubernetesApi.List(Named("res"), Named("res-external"), Named("res-old")))
            .On(HttpMethod.Delete, Services + "/res-external", HttpStatusCode.OK, "{}")
            .Fail(HttpMethod.Delete, Services + "/res-old", HttpStatusCode.NotFound);

        await NewClient().DeleteUnrenderedServicesAsync(api.Client(), Ns, Selector, ["res"], CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /api/v1/namespaces/reeve/services?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            "DELETE /api/v1/namespaces/reeve/services/res-external",
            "DELETE /api/v1/namespaces/reeve/services/res-old");
    }

    [Theory]
    [InlineData("Deployment", new[] { "daemonsets", "jobs" })]
    [InlineData("DaemonSet", new[] { "deployments", "jobs" })]
    [InlineData("Job", new[] { "deployments", "daemonsets" })]
    [InlineData("Service", new[] { "deployments", "daemonsets", "jobs" })]
    public async Task Deleting_the_other_workload_kinds_keeps_only_the_kind_in_use(string kept, string[] swept)
    {
        var api = EveryKindListed();

        await NewClient().DeleteOtherWorkloadKindsAsync(api.Client(), Ns, Selector, Enum.Parse<KubernetesObjectKind>(kept), CancellationToken.None);

        var expected = new List<string>();
        foreach (var kind in swept)
        {
            expected.AddRange(kind switch
            {
                "deployments" =>
                [
                    "GET /apis/apps/v1/namespaces/reeve/deployments?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
                    "DELETE /apis/apps/v1/namespaces/reeve/deployments/d1",
                ],
                "daemonsets" =>
                [
                    "GET /apis/apps/v1/namespaces/reeve/daemonsets?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
                    "DELETE /apis/apps/v1/namespaces/reeve/daemonsets/ds1",
                ],
                _ =>
                [
                    "GET /apis/batch/v1/namespaces/reeve/jobs?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
                    "DELETE /apis/batch/v1/namespaces/reeve/jobs/j1?propagationPolicy=Background",
                    "DELETE /apis/batch/v1/namespaces/reeve/jobs/j2?propagationPolicy=Background",
                ],
            });
        }

        api.RequestLines.Should().Equal(expected);
    }

    [Fact]
    public async Task Sweeping_scan_jobs_except_a_run_narrows_the_selector_with_notin()
    {
        var api = new RecordingKubernetesApi()
            .Get(Jobs, RecordingKubernetesApi.List(Named("j1")))
            .On(HttpMethod.Delete, Jobs + "/j1", HttpStatusCode.OK, "{}");

        await NewClient().DeleteScanJobsByLabelAsync(api.Client(), Ns, Selector, "run-7", CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/batch/v1/namespaces/reeve/jobs?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111,reeve-iot.dev/scan-run notin (run-7)&watch=false",
            "DELETE /apis/batch/v1/namespaces/reeve/jobs/j1?propagationPolicy=Background");
    }

    [Fact]
    public async Task Sweeping_scan_jobs_with_an_empty_run_to_keep_sweeps_them_all()
    {
        var api = new RecordingKubernetesApi().Get(Jobs, RecordingKubernetesApi.List());

        await NewClient().DeleteScanJobsByLabelAsync(api.Client(), Ns, Selector, string.Empty, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/batch/v1/namespaces/reeve/jobs?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false");
    }

    [Fact]
    public async Task Scaling_patches_the_first_deployment_with_a_merge_patch_under_the_providers_field_manager()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Named("d1", ""","spec":{"replicas":1}""")))
            .Fail(HttpMethod.Patch, Deployments + "/d1", HttpStatusCode.NotFound);

        await NewClient().ScaleDeploymentAsync(api.Client(), Ns, Selector, 0, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/apps/v1/namespaces/reeve/deployments?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            """PATCH /apis/apps/v1/namespaces/reeve/deployments/d1?fieldManager=reeve-workloads [application/merge-patch+json] {"spec":{"replicas":0}}""");
    }

    [Fact]
    public async Task Scaling_with_no_deployment_sends_only_the_list()
    {
        var api = new RecordingKubernetesApi().Get(Deployments, RecordingKubernetesApi.List());

        await NewClient().ScaleDeploymentAsync(api.Client(), Ns, Selector, 0, CancellationToken.None);

        api.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true, """{"spec":{"template":{"spec":{"nodeSelector":{"reeve-iot.dev/suspended-abcd1234":"true"}}}}}""")]
    [InlineData(false, """{"spec":{"template":{"spec":{"nodeSelector":{"reeve-iot.dev/suspended-abcd1234":null}}}}}""")]
    public async Task Suspending_a_daemonset_sets_or_clears_its_suspend_node_selector(bool suspended, string body)
    {
        var api = new RecordingKubernetesApi()
            .Get(DaemonSets, RecordingKubernetesApi.List(Named("ds1"), Named("ds2")))
            .Fail(HttpMethod.Patch, DaemonSets + "/ds1", HttpStatusCode.NotFound);

        await NewClient().SetDaemonSetSuspendedAsync(api.Client(), Ns, Selector, suspended, "abcd1234", CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/apps/v1/namespaces/reeve/daemonsets?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            $"PATCH /apis/apps/v1/namespaces/reeve/daemonsets/ds1 [application/merge-patch+json] {body}");
    }

    [Fact]
    public async Task Suspending_with_no_daemonset_sends_only_the_list()
    {
        var api = new RecordingKubernetesApi().Get(DaemonSets, RecordingKubernetesApi.List());

        await NewClient().SetDaemonSetSuspendedAsync(api.Client(), Ns, Selector, true, "abcd1234", CancellationToken.None);

        api.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Suspending_scan_jobs_patches_only_the_running_jobs_not_already_in_that_state()
    {
        var api = new RecordingKubernetesApi()
            .Get(Jobs, RecordingKubernetesApi.List(
                Named("done", ""","status":{"succeeded":1}"""),
                Named("held", ""","spec":{"suspend":true}"""),
                Named("running")))
            .On(HttpMethod.Patch, Jobs + "/running", HttpStatusCode.OK, "{}");

        await NewClient().SetScanJobsSuspendedAsync(api.Client(), Ns, Selector, true, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /apis/batch/v1/namespaces/reeve/jobs?labelSelector=app=matter,reeve-iot.dev/workload-instance=11111111-1111-1111-1111-111111111111&watch=false",
            """PATCH /apis/batch/v1/namespaces/reeve/jobs/running [application/merge-patch+json] {"spec":{"suspend":true}}""");
    }

    [Theory]
    [InlineData("Deployment", "/apis/apps/v1/namespaces/reeve/deployments/obj")]
    [InlineData("DaemonSet", "/apis/apps/v1/namespaces/reeve/daemonsets/obj")]
    [InlineData("Service", "/api/v1/namespaces/reeve/services/obj")]
    [InlineData("Secret", "/api/v1/namespaces/reeve/secrets/obj")]
    [InlineData("PersistentVolumeClaim", "/api/v1/namespaces/reeve/persistentvolumeclaims/obj")]
    public async Task Patching_metadata_sets_and_removes_labels_and_removes_annotations_by_kind(string kind, string path)
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Patch, path, HttpStatusCode.NotFound);

        await NewClient().PatchResourceMetadataAsync(
            api.Client(), Ns, Enum.Parse<KubernetesObjectKind>(kind), "obj",
            new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
            ["gone", "a"],
            ["note"],
            CancellationToken.None);

        api.RequestLines.Should().Equal(
            "PATCH " + path + """ [application/merge-patch+json] {"metadata":{"labels":{"b":"2","a":null,"gone":null},"annotations":{"note":null}}}""");
    }

    [Fact]
    public async Task Patching_metadata_without_annotations_to_remove_sends_no_annotations_member()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, Services + "/obj", HttpStatusCode.OK, "{}");

        await NewClient().PatchResourceMetadataAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj",
            new Dictionary<string, string> { ["a"] = "1" }, [], [], CancellationToken.None);

        api.RequestLines.Should().Equal(
            """PATCH /api/v1/namespaces/reeve/services/obj [application/merge-patch+json] {"metadata":{"labels":{"a":"1"}}}""");
    }

    [Fact]
    public async Task Patching_metadata_of_a_job_is_refused_without_a_request()
    {
        var api = new RecordingKubernetesApi();

        var act = () => NewClient().PatchResourceMetadataAsync(
            api.Client(), Ns, KubernetesObjectKind.Job, "obj",
            new Dictionary<string, string>(), [], [], CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentOutOfRangeException>())
            .Which.ParamName.Should().Be("kind");
        api.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Patching_metadata_propagates_a_refusal_other_than_not_found()
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Patch, Services + "/obj", HttpStatusCode.Forbidden);

        var act = () => NewClient().PatchResourceMetadataAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj",
            new Dictionary<string, string>(), [], [], CancellationToken.None);

        await act.Should().ThrowAsync<k8s.Autorest.HttpOperationException>();
    }

    [Fact]
    public async Task Reading_secret_values_decodes_the_requested_keys_only()
    {
        var api = new RecordingKubernetesApi()
            .Get(Secrets + "/creds", """{"metadata":{"name":"creds"},"data":{"user":"YWxpY2U=","other":"eA=="}}""");

        var values = await NewClient().ReadSecretValuesAsync(api.Client(), Ns, "creds", ["user", "missing"], CancellationToken.None);

        values.Should().Equal(new Dictionary<string, string> { ["user"] = "alice" });
        api.RequestLines.Should().Equal("GET /api/v1/namespaces/reeve/secrets/creds");
    }

    [Fact]
    public async Task A_null_client_is_refused_by_name_on_every_call()
    {
        var client = NewClient();
        var calls = new List<Func<Task>>
        {
            () => client.DeleteWorkloadByLabelAsync(null!, Ns, Selector, false, CancellationToken.None),
            () => client.DeleteOtherWorkloadKindsAsync(null!, Ns, Selector, KubernetesObjectKind.Job, CancellationToken.None),
            () => client.DeleteScanJobsByLabelAsync(null!, Ns, Selector, null, CancellationToken.None),
            () => client.ScaleDeploymentAsync(null!, Ns, Selector, 1, CancellationToken.None),
            () => client.SetDaemonSetSuspendedAsync(null!, Ns, Selector, true, "abcd1234", CancellationToken.None),
            () => client.SetScanJobsSuspendedAsync(null!, Ns, Selector, true, CancellationToken.None),
            () => client.PatchResourceMetadataAsync(null!, Ns, KubernetesObjectKind.Service, "x", new Dictionary<string, string>(), [], [], CancellationToken.None),
            () => client.ReadSecretValuesAsync(null!, Ns, "x", [], CancellationToken.None),
            () => client.ReadObjectManifestAsync(null!, Ns, KubernetesObjectKind.Service, "x", CancellationToken.None),
            () => client.ListAdoptableAsync(null!, Ns, CancellationToken.None),
            () => client.ListReadyNodesAsync(null!, new Dictionary<string, string>(), CancellationToken.None),
            () => client.ListNetworkAttachmentDefinitionsAsync(null!, Ns, CancellationToken.None),
            () => client.ReadWorkloadAsync(null!, Ns, Selector, CancellationToken.None),
            () => client.ReadWorkloadsAsync(null!, Ns, [], CancellationToken.None),
            () => client.ServerSideApplyAsync(null!, Ns, KubernetesObjectKind.Service, "x", "{}", "mgr", false, CancellationToken.None),
            () => client.EnsurePvcAsync(null!, Ns, new k8s.Models.V1PersistentVolumeClaim(), false, CancellationToken.None),
        };

        foreach (var call in calls)
        {
            Task? task = null;
            Action start = () => task = call();
            start.Should().NotThrow("the refusal is carried by the returned task");
            Func<Task> awaited = () => task!;
            (await awaited.Should().ThrowAsync<ArgumentNullException>()).Which.ParamName.Should().Be("client");
        }

        var watch = () => client.WatchWorkloadsAsync(null!, Ns, "x", CancellationToken.None);
        watch.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("client");
    }
}
