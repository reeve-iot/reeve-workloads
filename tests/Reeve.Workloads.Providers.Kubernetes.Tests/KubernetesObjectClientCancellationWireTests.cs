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

public sealed class KubernetesObjectClientCancellationWireTests : IDisposable
{
    private const string Ns = "reeve";
    private const string Deployments = "/apis/apps/v1/namespaces/reeve/deployments";
    private const string DaemonSets = "/apis/apps/v1/namespaces/reeve/daemonsets";
    private const string Jobs = "/apis/batch/v1/namespaces/reeve/jobs";
    private const string Pods = "/api/v1/namespaces/reeve/pods";
    private const string Events = "/api/v1/namespaces/reeve/events";
    private const string Claims = "/api/v1/namespaces/reeve/persistentvolumeclaims";
    private const string Service = "/api/v1/namespaces/reeve/services/obj";

    private readonly RecordingObjectClientLogger _logger = new();
    private readonly CancellationTokenSource _caller = new();

    public void Dispose() => _caller.Dispose();

    private KubernetesObjectClient NewClient() => new(_logger);

    private Func<HttpResponseMessage> CallerCancels() => () =>
    {
        _caller.Cancel();
        throw new OperationCanceledException(_caller.Token);
    };

    private static Func<HttpResponseMessage> TimesOut() => () => throw new OperationCanceledException("request timed out");

    private static V1PersistentVolumeClaim Desired(string size, IDictionary<string, string>? labels = null) => new()
    {
        Metadata = new V1ObjectMeta { Name = "data", Labels = labels },
        Spec = new V1PersistentVolumeClaimSpec
        {
            Resources = new V1VolumeResourceRequirements
            {
                Requests = new Dictionary<string, ResourceQuantity> { ["storage"] = new(size) },
            },
        },
    };

    private const string ExistingClaim = """
        {"metadata":{"name":"data","labels":{"inst":"old"}},
         "spec":{"volumeName":"pv1","resources":{"requests":{"storage":"1Gi"}}},"status":{"phase":"Bound"}}
        """;

    [Fact]
    public async Task An_apply_cancelled_by_the_caller_propagates()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, Service, CallerCancels());

        var act = () => NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", "{}", "reeve", force: false, _caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task An_apply_that_times_out_without_the_caller_cancelling_is_unreachable()
    {
        var api = new RecordingKubernetesApi().On(HttpMethod.Patch, Service, TimesOut());

        var outcome = await NewClient().ServerSideApplyAsync(
            api.Client(), Ns, KubernetesObjectKind.Service, "obj", "{}", "reeve", force: false, CancellationToken.None);

        outcome.Should().Be(KubernetesApplyOutcome.UnreachableOutcome("request timed out"));
        _logger.Lines.Should().Equal(
            "Warning 0/: SSA of Service obj in reeve could not reach the API server. <OperationCanceledException>");
    }

    [Fact]
    public async Task A_relabel_cancelled_by_the_caller_propagates_without_a_relabel_failure()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", ExistingClaim)
            .On(HttpMethod.Patch, Claims + "/data", CallerCancels());

        var act = () => NewClient().EnsurePvcAsync(
            api.Client(), Ns, Desired("1Gi", new Dictionary<string, string> { ["inst"] = "new" }), isAdoptedClaim: true, _caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_relabel_that_times_out_without_the_caller_cancelling_fails_the_apply()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", ExistingClaim)
            .On(HttpMethod.Patch, Claims + "/data", TimesOut());

        var act = () => NewClient().EnsurePvcAsync(
            api.Client(), Ns, Desired("1Gi", new Dictionary<string, string> { ["inst"] = "new" }), isAdoptedClaim: true, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.InnerException.Should().BeOfType<OperationCanceledException>();
    }

    [Fact]
    public async Task A_resize_cancelled_by_the_caller_propagates()
    {
        var api = new RecordingKubernetesApi()
            .Get(Claims + "/data", ExistingClaim)
            .On(HttpMethod.Patch, Claims + "/data", CallerCancels());

        var act = () => NewClient().EnsurePvcAsync(api.Client(), Ns, Desired("2Gi"), isAdoptedClaim: false, _caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task An_adoptable_listing_cancelled_by_the_caller_propagates()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .On(HttpMethod.Get, DaemonSets, CallerCancels());

        var act = () => NewClient().ListAdoptableAsync(api.Client(), Ns, _caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_claim_list_cancelled_by_the_caller_propagates_from_a_workload_read()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List("""
                {"metadata":{"name":"web"},"spec":{"selector":{},"template":{"spec":{"containers":[],
                 "volumes":[{"name":"v","persistentVolumeClaim":{"claimName":"data"}}]}}}}
                """))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .Get(Events, RecordingKubernetesApi.List())
            .On(HttpMethod.Get, Claims, CallerCancels());

        var act = () => NewClient().ReadWorkloadAsync(
            api.Client(), Ns, new Dictionary<string, string> { ["app"] = "web" }, _caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_best_effort_read_that_times_out_without_the_caller_cancelling_is_logged()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .On(HttpMethod.Get, DaemonSets, TimesOut());

        var raw = await NewClient().ReadWorkloadAsync(
            api.Client(), Ns, new Dictionary<string, string> { ["app"] = "web" }, CancellationToken.None);

        raw.Should().BeNull();
        _logger.Lines.Should().ContainSingle().Which.Should().EndWith("<OperationCanceledException>");
    }
}
