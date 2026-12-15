using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using k8s.Models;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesObjectClientWriteWireTests
{
    private const string Ns = "reeve";
    private const string Claims = "/api/v1/namespaces/reeve/persistentvolumeclaims";
    private const string Manifest = """{"apiVersion":"v1","kind":"Service","metadata":{"name":"obj"}}""";

    private readonly RecordingObjectClientLogger _logger = new();

    private KubernetesObjectClient NewClient() => new(_logger);

    [Theory]
    [InlineData("Deployment", "/apis/apps/v1/namespaces/reeve/deployments/obj")]
    [InlineData("DaemonSet", "/apis/apps/v1/namespaces/reeve/daemonsets/obj")]
    [InlineData("Service", "/api/v1/namespaces/reeve/services/obj")]
    [InlineData("Secret", "/api/v1/namespaces/reeve/secrets/obj")]
    [InlineData("Job", "/apis/batch/v1/namespaces/reeve/jobs/obj")]
    public async Task A_server_side_apply_patches_the_kinds_endpoint_with_the_field_manager(string kind, string path)
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, path, HttpStatusCode.OK, "{}");

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, Enum.Parse<KubernetesObjectKind>(kind), "obj", Manifest, "reeve", force: true, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Ok());
        api.RequestLines.Should().Equal($"PATCH {path}?fieldManager=reeve&force=true [application/apply-patch+yaml] {Manifest}");
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_server_side_apply_without_force_says_so()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.OK, "{}");

        await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        api.RequestLines.Should().Equal(
            $"PATCH /api/v1/namespaces/reeve/services/obj?fieldManager=reeve&force=false [application/apply-patch+yaml] {Manifest}");
    }

    [Fact]
    public async Task A_server_side_apply_of_a_claim_is_an_unknown_kind_without_a_request()
    {
        var api = new RecordingKubernetesApi();

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.PersistentVolumeClaim, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.ErrorOutcome("unknown object kind PersistentVolumeClaim"));
        api.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_conflict_naming_no_manager_is_a_conflict_with_an_unknown_owner()
    {
        var api = new RecordingKubernetesApi().On(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.Conflict, "not a status");

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Conflict(null));
        _logger.Lines.Should().Equal(
            "Warning 0/: SSA 409 conflict applying Service obj in reeve: owned by field manager unknown.");
    }

    [Fact]
    public async Task A_conflict_only_with_the_appliers_own_update_takes_the_fields_back_with_force()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, "/apis/apps/v1/namespaces/reeve/deployments/obj",
            request => request.RequestUri!.Query.Contains("force=true", StringComparison.Ordinal)
                ? RecordingKubernetesApi.Ok("{}")
                : ConflictResponse("Apply failed with 1 conflict: conflict with \\\"reeve\\\" using apps/v1: .spec.replicas"));

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Deployment, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Ok());
        api.RequestLines.Select(line => line.Split(' ')[1]).Should().Equal(
            "/apis/apps/v1/namespaces/reeve/deployments/obj?fieldManager=reeve&force=false",
            "/apis/apps/v1/namespaces/reeve/deployments/obj?fieldManager=reeve&force=true");
    }

    [Fact]
    public async Task A_conflict_that_also_names_another_manager_is_not_forced()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, "/apis/apps/v1/namespaces/reeve/deployments/obj",
            _ => ConflictResponse("Apply failed with 2 conflicts: conflict with \\\"reeve\\\" using apps/v1: .spec.replicas\\nconflict with \\\"helm\\\" using apps/v1: .spec.template"));

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Deployment, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Conflict("reeve"));
        api.RequestLines.Should().ContainSingle();
    }

    private static HttpResponseMessage ConflictResponse(string message) => new(HttpStatusCode.Conflict)
    {
        Content = new StringContent(RecordingKubernetesApi.Status(409, message), System.Text.Encoding.UTF8, "application/json"),
    };

    [Fact]
    public async Task A_conflict_names_the_manager_from_the_status_message()
    {
        var api = new RecordingKubernetesApi().On(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.Conflict,
            RecordingKubernetesApi.Status(409, "Apply failed with 1 conflict: conflict with \\\"helm\\\" using v1: .spec.type"));

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Conflict("helm"));
        _logger.Lines.Should().Equal(
            "Warning 0/: SSA 409 conflict applying Service obj in reeve: owned by field manager helm.");
    }

    [Fact]
    public async Task A_rejection_whose_body_is_not_a_status_carries_its_first_500_characters()
    {
        var body = new string('x', 600);
        var api = new RecordingKubernetesApi().On(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.UnprocessableEntity, body);

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.RejectedOutcome(new string('x', 500)));
        _logger.Lines.Should().Equal(
            $"Warning 0/: SSA of Service obj in reeve was REJECTED (422) — the spec cannot apply as written: {new string('x', 500)} <HttpOperationException>");
    }

    [Theory]
    [InlineData(500)]
    [InlineData(429)]
    [InlineData(401)]
    public async Task A_retryable_api_error_carries_the_status_message(int status)
    {
        var api = new RecordingKubernetesApi().Fail(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", (HttpStatusCode)status, "try later");

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.ErrorOutcome("try later"));
        _logger.Lines.Should().Equal("Warning 0/: SSA of Service obj in reeve failed: try later <HttpOperationException>");
    }

    [Fact]
    public async Task An_api_error_with_an_empty_body_carries_the_exception_message()
    {
        var api = new RecordingKubernetesApi().On(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.BadGateway, string.Empty);

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Error.Should().Be("Operation returned an invalid status code 'BadGateway', response body ");
        outcome.Rejected.Should().BeFalse();
    }

    [Fact]
    public async Task An_unreachable_api_server_is_reported_as_unreachable()
    {
        var api = new RecordingKubernetesApi().Unreachable(HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj");

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.UnreachableOutcome("connection refused"));
        _logger.Lines.Should().Equal(
            "Warning 0/: SSA of Service obj in reeve could not reach the API server. <HttpRequestException>");
    }

    [Fact]
    public async Task A_cancelled_apply_propagates()
    {
        using var cts = new CancellationTokenSource();
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", () =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var act = () => NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", Manifest, "reeve", force: false, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    private static V1PersistentVolumeClaim Desired(string size, IDictionary<string, string>? labels = null) => new()
    {
        Metadata = new V1ObjectMeta { Name = "data", Labels = labels },
        Spec = new V1PersistentVolumeClaimSpec
        {
            StorageClassName = "fast",
            Resources = new V1VolumeResourceRequirements
            {
                Requests = new Dictionary<string, ResourceQuantity> { ["storage"] = new(size) },
            },
        },
    };

    private static string Existing(string size, string labels = "{}", string extra = "") => """
        {"metadata":{"name":"data","uid":"u1","resourceVersion":"7","labels":LABELS EXTRA},
         "spec":{"storageClassName":"fast","volumeName":"pv1","resources":{"requests":{"storage":"SIZE"}}},
         "status":{"phase":"Bound"}}
        """.Replace("LABELS", labels, StringComparison.Ordinal)
        .Replace(" EXTRA", extra, StringComparison.Ordinal)
        .Replace("SIZE", size, StringComparison.Ordinal);

    [Fact]
    public async Task An_absent_claim_is_read_then_created()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Post, Claims, HttpStatusCode.Created, "{}");

        await NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: false, CancellationToken.None);

        api.Requests.Should().HaveCount(2);
        api.Requests[0].ToString().Should().Be("GET /api/v1/namespaces/reeve/persistentvolumeclaims/data");
        api.Requests[1].Method.Should().Be("POST");
        api.Requests[1].Target.Should().Be(Claims);
        api.Requests[1].Body.Should().Be(
            """{"metadata":{"name":"data"},"spec":{"resources":{"requests":{"storage":"1Gi"}},"storageClassName":"fast"}}""");
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task An_absent_adopted_claim_is_refused_and_logged()
    {
        var api = new RecordingKubernetesApi();

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: true, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(
            "Restore binding requires the retained persistent volume claim 'data' in 'reeve' to already exist, but it is absent (it may have been purged, or never existed). Refusing to create a fresh empty volume for a restore — uninstall and reinstall without restoring, or select a different retained volume.");
        api.Requests.Should().ContainSingle();
        _logger.Lines.Should().Equal(
            "Warning 0/: Restore apply for adopted claim PVC data in reeve FAILED: the retained PVC does not exist (purged/never-existed) — refusing to create a FRESH EMPTY PVC while claiming a restore (fail-closed). The apply fails and the instance surfaces the reason.");
    }

    [Fact]
    public async Task A_failed_claim_read_propagates()
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Get, Claims + "/data", HttpStatusCode.Forbidden);

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: false, CancellationToken.None);

        await act.Should().ThrowAsync<k8s.Autorest.HttpOperationException>();
        api.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_claim_without_a_name_is_refused()
    {
        var api = new RecordingKubernetesApi();

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, new V1PersistentVolumeClaim(), isAdoptedClaim: false, CancellationToken.None);

        (await act.Should().ThrowAsync<ArgumentException>()).Which.ParamName.Should().Be("pvc");
        api.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_terminating_claim_is_reported_as_terminating()
    {
        var api = new RecordingKubernetesApi().Get(
            Claims + "/data", Existing("1Gi", extra: ""","deletionTimestamp":"2026-01-01T00:00:00Z" """));

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: true, CancellationToken.None);

        await act.Should().ThrowAsync<KubernetesPvcTerminatingException>();
        api.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_smaller_claim_with_other_labels_is_relabelled_then_grown()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", Existing("1Gi", """{"keep":"k","inst":"old"}"""))
            .On(HttpMethod.Patch, Claims + "/data", HttpStatusCode.OK, "{}");

        await NewClient().EnsurePvcAsync(
            api.Client(), Ns, Desired("2Gi", new Dictionary<string, string> { ["inst"] = "new", ["app"] = "a" }),
            isAdoptedClaim: true, CancellationToken.None);

        api.RequestLines.Should().Equal(
            "GET /api/v1/namespaces/reeve/persistentvolumeclaims/data",
            """PATCH /api/v1/namespaces/reeve/persistentvolumeclaims/data [application/merge-patch+json] {"metadata":{"labels":{"inst":"new","app":"a"}}}""",
            """PATCH /api/v1/namespaces/reeve/persistentvolumeclaims/data [application/merge-patch+json] {"spec":{"resources":{"requests":{"storage":"2Gi"}}}}""");
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_claim_already_carrying_the_labels_and_size_is_left_alone()
    {
        var api = new RecordingKubernetesApi().Get(Claims + "/data", Existing("2Gi", """{"inst":"new"}"""));

        await NewClient().EnsurePvcAsync(
            api.Client(), Ns, Desired("1Gi", new Dictionary<string, string> { ["inst"] = "new" }),
            isAdoptedClaim: false, CancellationToken.None);

        api.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_failed_relabel_fails_the_apply_and_is_logged()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", Existing("1Gi"))
            .Fail(HttpMethod.Patch, Claims + "/data", HttpStatusCode.Forbidden);

        var act = () => NewClient().EnsurePvcAsync(
            api.Client(), Ns, Desired("2Gi", new Dictionary<string, string> { ["inst"] = "new" }),
            isAdoptedClaim: true, CancellationToken.None);

        var thrown = (await act.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.Message.Should().Be("Failed to relabel adopted PVC 'data' in 'reeve' to the current instance (retried next reconcile pass).");
        thrown.InnerException.Should().BeOfType<k8s.Autorest.HttpOperationException>();
        api.Requests.Should().HaveCount(2);
        _logger.Lines.Should().Equal(
            "Warning 0/: Could not relabel adopted PVC data in reeve to the current instance — failing this apply so the reconciler RETRIES; the runtime stays down until the adopted PVC is relabelled (a label-based teardown must not miss it). <HttpOperationException>");
    }

    [Theory]
    [InlineData(422)]
    [InlineData(403)]
    [InlineData(400)]
    public async Task A_refused_resize_is_logged_and_left_as_is(int status)
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", Existing("1Gi"))
            .Fail(HttpMethod.Patch, Claims + "/data", (HttpStatusCode)status);

        await NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("2Gi"), isAdoptedClaim: false, CancellationToken.None);

        api.Requests.Should().HaveCount(2);
        _logger.Lines.Should().Equal(
            $"Information 424462898/PvcResizeRejected: PVC data in reeve needs a larger size but the API server rejected the resize ({(HttpStatusCode)status}); the StorageClass likely does not allow expansion — leaving as-is.");
    }

    [Fact]
    public async Task A_resize_failing_otherwise_propagates()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", Existing("1Gi"))
            .Fail(HttpMethod.Patch, Claims + "/data", HttpStatusCode.InternalServerError);

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("2Gi"), isAdoptedClaim: false, CancellationToken.None);

        await act.Should().ThrowAsync<k8s.Autorest.HttpOperationException>();
    }

    [Fact]
    public async Task An_unbound_claim_of_another_class_is_deleted_with_preconditions_and_logged()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", """
                {"metadata":{"name":"data","uid":"u1","resourceVersion":"7"},
                 "spec":{"storageClassName":"slow","resources":{"requests":{"storage":"1Gi"}}},
                 "status":{"phase":"Pending"}}
                """)
            .On(HttpMethod.Delete, Claims + "/data", HttpStatusCode.OK, "{}");

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: false, CancellationToken.None);

        await act.Should().ThrowAsync<KubernetesPvcTerminatingException>();
        api.RequestLines.Should().Equal(
            "GET /api/v1/namespaces/reeve/persistentvolumeclaims/data",
            """DELETE /api/v1/namespaces/reeve/persistentvolumeclaims/data [application/json] {"preconditions":{"resourceVersion":"7","uid":"u1"}}""");
        _logger.Lines.Should().Equal(
            "Warning 0/: PVC data in reeve is unbound with storage class slow, but the current class is fast. Kubernetes cannot change a claim's class, so the claim (which holds no data) is deleted and created again once it is gone.");
    }

    [Fact]
    public async Task An_unbound_claim_that_changed_before_its_delete_is_kept()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", """
                {"metadata":{"name":"data","uid":"u1","resourceVersion":"7"},
                 "spec":{"resources":{"requests":{"storage":"1Gi"}}},
                 "status":{"phase":"Pending"}}
                """)
            .Fail(HttpMethod.Delete, Claims + "/data", HttpStatusCode.Conflict);

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("1Gi"), isAdoptedClaim: false, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(
            "Persistent volume claim 'data' in 'reeve' changed after it was read as unbound (it may have bound); it is kept and read again next pass.");
        _logger.Lines.Should().Equal(
            "Warning 0/: PVC data in reeve is unbound with storage class (none), but the current class is fast. Kubernetes cannot change a claim's class, so the claim (which holds no data) is deleted and created again once it is gone.");
    }

    [Fact]
    public async Task A_conflict_naming_the_manager_in_a_plain_body_is_still_parsed()
    {
        var api = new RecordingKubernetesApi().On(
            HttpMethod.Patch, "/api/v1/namespaces/reeve/services/obj", HttpStatusCode.Conflict, "Apply failed with 1 conflict: conflict with \"helm\": .spec.type");

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", "{}", "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.Conflict("helm"));
    }
}
