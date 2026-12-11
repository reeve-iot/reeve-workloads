using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

public sealed class KubernetesObjectClientWatchWireTests
{
    private const string Ns = "reeve";
    private const string Deployments = "/apis/apps/v1/namespaces/reeve/deployments";
    private const string DaemonSets = "/apis/apps/v1/namespaces/reeve/daemonsets";
    private const string Pods = "/api/v1/namespaces/reeve/pods";
    private const string Selector = "reeve-iot.dev/workload-instance";
    private const string InstanceA = "aaaaaaaa-0000-0000-0000-000000000001";

    private static string Line(string type, string name, string? instance, string resourceVersion)
    {
        var labels = instance is null ? "{}" : $$"""{"reeve-iot.dev/workload-instance":"{{instance}}"}""";
        return $$$$"""{"type":"{{{{type}}}}","object":{"metadata":{"name":"{{{{name}}}}","resourceVersion":"{{{{resourceVersion}}}}","labels":{{{{labels}}}}}}}""";
    }

    private static Func<HttpRequestMessage, HttpResponseMessage> ListThenWatch(string listVersion, params string[] lines) =>
        request => Uri.UnescapeDataString(request.RequestUri!.Query).Contains("watch=true", StringComparison.Ordinal)
            ? RecordingKubernetesApi.Ok(string.Join("\n", [.. lines, Line("BOOKMARK", string.Empty, null, "99")]) + "\n")
            : RecordingKubernetesApi.Ok($$"""{"metadata":{"resourceVersion":"{{listVersion}}"},"items":[]}""");

    private static async Task<(List<WorkloadWatchEvent> Events, Exception? Fault)> Drain(IAsyncEnumerable<WorkloadWatchEvent> stream)
    {
        var events = new List<WorkloadWatchEvent>();
        try
        {
            await foreach (var ev in stream)
            {
                events.Add(ev);
            }
        }
        catch (Exception ex)
        {
            return (events, ex);
        }

        return (events, null);
    }

    [Fact]
    public async Task A_watch_lists_three_kinds_reports_synced_then_streams_each_change_with_its_instance()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, ListThenWatch(
                "10",
                Line("ADDED", "web", InstanceA, "11"),
                Line("BOOKMARK", "", null, "12"),
                Line("MODIFIED", "web", InstanceA, "13")))
            .On(HttpMethod.Get, DaemonSets, ListThenWatch("20"))
            .On(HttpMethod.Get, Pods, ListThenWatch("30", Line("DELETED", "web-1", "not-a-guid", "31")));

        var (events, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        fault.Should().BeNull();
        events[0].Should().Be(WorkloadWatchEvent.Synced());
        events.Skip(1).Should().BeEquivalentTo(
        [
            WorkloadWatchEvent.Changed(Guid.Parse(InstanceA), "11"),
            WorkloadWatchEvent.Changed(Guid.Parse(InstanceA), "13"),
            WorkloadWatchEvent.Changed(null, "31"),
        ]);
        events.Where(e => e.InstanceId is not null).Select(e => e.ResourceVersion).Should().Equal("11", "13");

        var lines = api.RequestLines;
        lines.Take(3).Should().Equal(
            $"GET {Deployments}?labelSelector={Selector}&watch=false",
            $"GET {DaemonSets}?labelSelector={Selector}&watch=false",
            $"GET {Pods}?labelSelector={Selector}&watch=false");
        lines.Skip(3).Should().BeEquivalentTo(
        [
            $"GET {Deployments}?allowWatchBookmarks=true&labelSelector={Selector}&resourceVersion=10&watch=true",
            $"GET {DaemonSets}?allowWatchBookmarks=true&labelSelector={Selector}&resourceVersion=20&watch=true",
            $"GET {Pods}?allowWatchBookmarks=true&labelSelector={Selector}&resourceVersion=30&watch=true",
        ]);
    }

    [Fact]
    public async Task An_expired_resource_version_ends_the_watch_with_a_relist_signal()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, ListThenWatch(
                "10",
                """{"type":"ERROR","object":{"kind":"Status","apiVersion":"v1","status":"Failure","message":"too old resource version: 10 (50)","reason":"Expired","code":410}}"""))
            .On(HttpMethod.Get, DaemonSets, ListThenWatch("20"))
            .On(HttpMethod.Get, Pods, ListThenWatch("30"));

        var (events, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        events[0].Should().Be(WorkloadWatchEvent.Synced());
        fault.Should().BeOfType<WorkloadWatchResourceVersionTooOldException>()
            .Which.Message.Should().Be("Kubernetes watch resourceVersion expired (410 Gone) — a re-list is required.");
    }

    [Fact]
    public async Task A_gone_watch_request_ends_the_watch_with_a_relist_signal()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, request =>
                Uri.UnescapeDataString(request.RequestUri!.Query).Contains("watch=true", StringComparison.Ordinal)
                    ? RecordingKubernetesApi.Refused(HttpStatusCode.Gone)
                    : RecordingKubernetesApi.Ok(RecordingKubernetesApi.List()))
            .On(HttpMethod.Get, DaemonSets, ListThenWatch("20"))
            .On(HttpMethod.Get, Pods, ListThenWatch("30"));

        var (_, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        fault.Should().BeOfType<WorkloadWatchResourceVersionTooOldException>()
            .Which.InnerException.Should().BeOfType<k8s.Autorest.HttpOperationException>();
    }

    [Fact]
    public async Task Any_other_watch_failure_ends_the_watch_with_that_failure()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, ListThenWatch("10"))
            .On(HttpMethod.Get, DaemonSets, request =>
                Uri.UnescapeDataString(request.RequestUri!.Query).Contains("watch=true", StringComparison.Ordinal)
                    ? RecordingKubernetesApi.Refused(HttpStatusCode.Forbidden)
                    : RecordingKubernetesApi.Ok(RecordingKubernetesApi.List()))
            .On(HttpMethod.Get, Pods, ListThenWatch("30"));

        var (_, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        fault.Should().BeOfType<k8s.Autorest.HttpOperationException>()
            .Which.Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_failed_initial_list_fails_before_synced()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, ListThenWatch("10"))
            .Fail(HttpMethod.Get, DaemonSets, HttpStatusCode.Forbidden);

        var (events, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        events.Should().BeEmpty();
        fault.Should().BeOfType<k8s.Autorest.HttpOperationException>();
        api.Requests.Should().HaveCount(2);
    }
}
