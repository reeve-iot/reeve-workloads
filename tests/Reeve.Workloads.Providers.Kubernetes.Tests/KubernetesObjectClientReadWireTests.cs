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

public sealed class KubernetesObjectClientReadWireTests
{
    private const string Ns = "reeve";
    private const string Deployments = "/apis/apps/v1/namespaces/reeve/deployments";
    private const string DaemonSets = "/apis/apps/v1/namespaces/reeve/daemonsets";
    private const string Jobs = "/apis/batch/v1/namespaces/reeve/jobs";
    private const string Pods = "/api/v1/namespaces/reeve/pods";
    private const string Events = "/api/v1/namespaces/reeve/events";
    private const string Claims = "/api/v1/namespaces/reeve/persistentvolumeclaims";
    private const string InstanceA = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string InstanceB = "bbbbbbbb-0000-0000-0000-000000000002";

    private static readonly Dictionary<string, string> Selector = new() { ["reeve-iot.dev/workload-instance"] = InstanceA };

    private readonly RecordingObjectClientLogger _logger = new();

    private KubernetesObjectClient NewClient() => new(_logger);

    private static string Deployment(string name, string instance, string claim = "") => $$$$"""
        {"metadata":{"name":"{{{{name}}}}","labels":{"reeve-iot.dev/workload-instance":"{{{{instance}}}}"}},
         "spec":{"replicas":2,"selector":{},"template":{"spec":{"containers":[],"volumes":[{{{{claim}}}}]}}},
         "status":{"readyReplicas":1}}
        """;

    private static string Claim(string name) => $$$$"""{"name":"v-{{{{name}}}}","persistentVolumeClaim":{"claimName":"{{{{name}}}}"}}""";

    private static string Pod(string name, string instance, string phase, string statuses = "") => $$$$"""
        {"metadata":{"name":"{{{{name}}}}","labels":{"reeve-iot.dev/workload-instance":"{{{{instance}}}}"}},
         "status":{"phase":"{{{{phase}}}}","containerStatuses":[{{{{statuses}}}}]}}
        """;

    private static string Container(int restarts, string? image, string state = "{}") =>
        $$$$"""{"name":"c","ready":false,"restartCount":{{{{restarts}}}},"image":{{{{(image is null ? "null" : $"\"{image}\"")}}}},"imageID":"","state":{{{{state}}}}}""";

    private static string Event(string involved, string reason, string time, string type = "Normal") => $$$$"""
        {"metadata":{"name":"e-{{{{reason}}}}"},"involvedObject":{"name":"{{{{involved}}}}"},"reason":"{{{{reason}}}}","message":"m-{{{{reason}}}}","type":"{{{{type}}}}",{{{{time}}}}}
        """;

    private static string Job(string name, string instance) => $$$$"""
        {"metadata":{"name":"{{{{name}}}}","labels":{"reeve-iot.dev/workload-instance":"{{{{instance}}}}"}},"spec":{"template":{"spec":{"containers":[]}}},"status":{"active":1}}
        """;

    private static HttpResponseMessage EventsFor(HttpRequestMessage request, IReadOnlyDictionary<string, string[]> byName)
    {
        var query = Uri.UnescapeDataString(request.RequestUri!.Query);
        foreach (var (name, items) in byName)
        {
            if (query.Contains($"involvedObject.name={name}&", StringComparison.Ordinal))
            {
                return RecordingKubernetesApi.Ok(RecordingKubernetesApi.List(items));
            }
        }

        return RecordingKubernetesApi.Ok(RecordingKubernetesApi.List());
    }

    [Fact]
    public async Task A_workload_read_lists_objects_jobs_pods_events_per_object_and_claims_in_order()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA, Claim("data") + "," + Claim("gone"))))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List(Job("scan-1", InstanceA)))
            .Get(Pods, RecordingKubernetesApi.List(
                Pod("web-1", InstanceA, "Running", Container(2, "img:a")),
                Pod("web-2", InstanceA, "Running", Container(1, "img:b"))))
            .On(HttpMethod.Get, Events, request => EventsFor(request, new Dictionary<string, string[]>
            {
                ["web"] = [Event("web", "Scaled", "\"lastTimestamp\":\"2026-01-01T00:00:03Z\"")],
                ["web-1"] = [Event("web-1", "Pulled", "\"lastTimestamp\":\"2026-01-01T00:00:01Z\"", "Warning")],
            }))
            .Get(Claims, RecordingKubernetesApi.List("""{"metadata":{"name":"data"}}"""));

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        api.RequestLines.Should().Equal(
            $"GET {Deployments}?labelSelector=reeve-iot.dev/workload-instance={InstanceA}&watch=false",
            $"GET {DaemonSets}?labelSelector=reeve-iot.dev/workload-instance={InstanceA}&watch=false",
            $"GET {Jobs}?labelSelector=reeve-iot.dev/workload-instance={InstanceA}&watch=false",
            $"GET {Pods}?labelSelector=reeve-iot.dev/workload-instance={InstanceA}&watch=false",
            $"GET {Events}?fieldSelector=involvedObject.name=web&watch=false",
            $"GET {Events}?fieldSelector=involvedObject.name=web-1&watch=false",
            $"GET {Events}?fieldSelector=involvedObject.name=web-2&watch=false",
            $"GET {Claims}?watch=false");
        raw.Should().NotBeNull();
        raw!.Found.Should().BeTrue();
        raw.Kind.Should().Be("Deployment");
        raw.DesiredReplicas.Should().Be(2);
        raw.ReadyReplicas.Should().Be(1);
        raw.PodRestartCount.Should().Be(2);
        raw.ObservedImage.Should().Be("img:a");
        raw.AllPodsRunning.Should().BeTrue();
        raw.AnyPodFailed.Should().BeFalse();
        raw.HasPods.Should().BeTrue();
        raw.PodsRead.Should().BeTrue();
        raw.Jobs.Select(j => j.Name).Should().Equal("scan-1");
        raw.MissingClaims.Should().Equal("gone");
        raw.Events.Should().Equal(
            (new DateTimeOffset(2026, 1, 1, 0, 0, 1, TimeSpan.Zero), "Pulled", "m-Pulled", true),
            (new DateTimeOffset(2026, 1, 1, 0, 0, 3, TimeSpan.Zero), "Scaled", "m-Scaled", false));
        _logger.Lines.Should().BeEmpty();
    }

    [Fact]
    public async Task A_daemonset_workload_reports_its_scheduled_and_ready_counts_and_reads_no_claims_without_mounts()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Get(DaemonSets, RecordingKubernetesApi.List("""
                {"metadata":{"name":"agent"},"spec":{"selector":{},"template":{"spec":{"containers":[]}}},
                 "status":{"desiredNumberScheduled":3,"numberReady":2,"currentNumberScheduled":3,"numberMisscheduled":0}}
                """))
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .Get(Events, RecordingKubernetesApi.List());

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        api.RequestLines.Should().HaveCount(5);
        api.RequestLines[^1].Should().Be($"GET {Events}?fieldSelector=involvedObject.name=agent&watch=false");
        raw!.Kind.Should().Be("DaemonSet");
        raw.DesiredReplicas.Should().Be(3);
        raw.ReadyReplicas.Should().Be(2);
        raw.HasPods.Should().BeFalse();
        raw.AllPodsRunning.Should().BeFalse();
        raw.AnyPodFailed.Should().BeFalse();
        raw.PodRestartCount.Should().Be(0);
        raw.ObservedImage.Should().BeNull();
        raw.MissingClaims.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_blipped_read_after_the_objects_is_logged_and_the_status_is_still_returned()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA, Claim("data"))))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Fail(HttpMethod.Get, Jobs, HttpStatusCode.InternalServerError)
            .Fail(HttpMethod.Get, Pods, HttpStatusCode.InternalServerError)
            .Fail(HttpMethod.Get, Events, HttpStatusCode.InternalServerError)
            .Fail(HttpMethod.Get, Claims, HttpStatusCode.InternalServerError);

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw!.Found.Should().BeTrue();
        raw.PodsRead.Should().BeFalse();
        raw.Jobs.Should().BeEmpty();
        raw.MissingClaims.Should().BeEmpty();
        api.Requests.Should().HaveCount(6);
        _logger.Lines.Should().Equal(
            $"Debug 1226526030/ScanJobListFailed: Listing scan Jobs by label reeve-iot.dev/workload-instance={InstanceA} in reeve blipped; returning workload status with no Jobs. <HttpOperationException>",
            $"Debug 730025262/WorkloadPodReadFailed: Reading pods for workload reeve-iot.dev/workload-instance={InstanceA} in reeve blipped; returning workload status best-effort. <HttpOperationException>",
            "Debug 215899043/WorkloadEventReadFailed: Reading events for web in reeve blipped; returning workload status without that slice. <HttpOperationException>",
            "Debug 1623580962/ClaimListFailed: Listing claims in reeve failed; reporting no missing volumes this pass. <HttpOperationException>");
    }

    [Fact]
    public async Task A_failed_object_list_reports_unreachable_and_reads_nothing_else()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Unreachable(HttpMethod.Get, DaemonSets);

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw.Should().BeNull();
        api.Requests.Should().HaveCount(2);
        _logger.Lines.Should().Equal(
            $"Debug 478179926/WorkloadObjectReadFailed: Reading workload object by label reeve-iot.dev/workload-instance={InstanceA} in reeve failed; reporting unreachable. <HttpRequestException>");
    }

    [Fact]
    public async Task A_workload_with_only_jobs_is_not_found_and_reads_no_pods()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List(Job("scan-1", InstanceA)));

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw!.Found.Should().BeFalse();
        raw.Jobs.Should().ContainSingle();
        api.Requests.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("Running", """{"waiting":{"reason":"CrashLoopBackOff"}}""", true, true)]
    [InlineData("Running", """{"waiting":{"reason":"ImagePullBackOff"}}""", true, true)]
    [InlineData("Running", """{"waiting":{"reason":"ErrImagePull"}}""", true, true)]
    [InlineData("Running", """{"waiting":{"reason":"ContainerCreating"}}""", true, false)]
    [InlineData("Running", """{"terminated":{"exitCode":1}}""", true, true)]
    [InlineData("Running", """{"terminated":{"exitCode":0}}""", true, false)]
    [InlineData("Failed", "{}", false, true)]
    [InlineData("Pending", "{}", false, false)]
    [InlineData("Succeeded", "{}", false, false)]
    public async Task A_pod_summary_reads_running_and_failure_from_phase_and_container_state(
        string phase, string state, bool allRunning, bool anyFailed)
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List(
                Pod("web-0", InstanceA, "Running", Container(0, "img:0")),
                Pod("web-1", InstanceA, phase, Container(0, "img:1", state))))
            .Get(Events, RecordingKubernetesApi.List());

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw!.AllPodsRunning.Should().Be(allRunning);
        raw.AnyPodFailed.Should().Be(anyFailed);
    }

    [Fact]
    public async Task A_pod_summary_takes_the_highest_restart_count_and_the_first_reported_image()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List(
                """{"metadata":{"name":"web-0"},"status":{"phase":"Running"}}""",
                Pod("web-1", InstanceA, "Running", Container(3, null) + "," + Container(1, "img:second")),
                Pod("web-2", InstanceA, "Running", Container(7, "img:third"))))
            .Get(Events, RecordingKubernetesApi.List());

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw!.PodRestartCount.Should().Be(7);
        raw.ObservedImage.Should().Be("img:second");
        raw.AllPodsRunning.Should().BeTrue();
    }

    [Fact]
    public async Task Events_take_the_best_timestamp_keep_the_latest_twenty_in_time_order_and_drop_other_objects()
    {
        var items = new List<string>
        {
            Event("web", "first-seen", "\"firstTimestamp\":\"2026-01-01T00:00:30Z\""),
            Event("web", "event-time", "\"eventTime\":\"2026-01-01T00:00:31.000000Z\",\"firstTimestamp\":\"2026-01-01T00:00:01Z\""),
            Event("web", "created", "\"metadata\":{\"name\":\"c\",\"creationTimestamp\":\"2026-01-01T00:00:32Z\"}"),
            Event("web", "timeless", "\"count\":1"),
            Event("other", "foreign", "\"lastTimestamp\":\"2026-01-01T00:00:59Z\""),
        };
        for (var i = 0; i < 17; i++)
        {
            items.Add(Event("web", $"tick-{i:00}", $"\"lastTimestamp\":\"2026-01-01T00:01:{i:00}Z\",\"eventTime\":\"2026-01-01T00:00:00.000000Z\""));
        }

        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .On(HttpMethod.Get, Events, request => EventsFor(request, new Dictionary<string, string[]> { ["web"] = [.. items] }));

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        var reasons = raw!.Events.Select(e => e.Reason).ToList();
        reasons.Should().HaveCount(20);
        reasons.Take(3).Should().Equal("first-seen", "event-time", "created");
        reasons.Skip(3).Should().Equal(Enumerable.Range(0, 17).Select(i => $"tick-{i:00}"));
        raw.Events[0].AtUtc.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 30, TimeSpan.Zero));
        raw.Events[1].AtUtc.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 31, TimeSpan.Zero));
        raw.Events[2].AtUtc.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 32, TimeSpan.Zero));
    }

    [Fact]
    public async Task A_fleet_read_lists_each_kind_once_and_splits_it_by_instance()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(
                Deployment("web-a", InstanceA, Claim("data-a")),
                Deployment("web-x", "not-a-guid")))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List(Job("scan-b", InstanceB)))
            .Get(Pods, RecordingKubernetesApi.List(
                Pod("web-a-1", InstanceA, "Running", Container(4, "img:a")),
                Pod("web-b-1", InstanceB, "Running", Container(9, "img:b"))))
            .Get(Events, RecordingKubernetesApi.List(
                Event("web-a-1", "Started", "\"lastTimestamp\":\"2026-01-01T00:00:01Z\""),
                Event("scan-b", "Completed", "\"lastTimestamp\":\"2026-01-01T00:00:02Z\"")))
            .Get(Claims, RecordingKubernetesApi.List());

        var raws = await NewClient().ReadWorkloadsAsync(
            api.Client(), Ns, [Guid.Parse(InstanceA), Guid.Parse(InstanceB), Guid.Parse(InstanceA)], CancellationToken.None);

        api.RequestLines.Should().Equal(
            $"GET {Deployments}?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            $"GET {DaemonSets}?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            $"GET {Jobs}?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            $"GET {Pods}?labelSelector=reeve-iot.dev/workload-instance&watch=false",
            $"GET {Events}?watch=false",
            $"GET {Claims}?watch=false");
        raws.Keys.Should().Equal(Guid.Parse(InstanceA), Guid.Parse(InstanceB));
        var a = raws[Guid.Parse(InstanceA)];
        a.Found.Should().BeTrue();
        a.PodRestartCount.Should().Be(4);
        a.Events.Select(e => e.Reason).Should().Equal("Started");
        a.MissingClaims.Should().Equal("data-a");
        var b = raws[Guid.Parse(InstanceB)];
        b.Found.Should().BeFalse();
        b.Jobs.Select(j => j.Name).Should().Equal("scan-b");
        _logger.Lines.Should().BeEmpty();
    }

    private static string DaemonSet(string name, string instance, string claim) => $$$$"""
        {"metadata":{"name":"{{{{name}}}}","labels":{"reeve-iot.dev/workload-instance":"{{{{instance}}}}"}},
         "spec":{"selector":{},"template":{"spec":{"containers":[],"volumes":[{{{{claim}}}}]}}},
         "status":{"desiredNumberScheduled":1,"numberReady":1,"currentNumberScheduled":1,"numberMisscheduled":0}}
        """;

    [Fact]
    public async Task A_daemonset_workload_names_its_missing_mounted_claims()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Get(DaemonSets, RecordingKubernetesApi.List(DaemonSet("agent", InstanceA, Claim("gone"))))
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .Get(Events, RecordingKubernetesApi.List())
            .Get(Claims, RecordingKubernetesApi.List());

        var raw = await NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, CancellationToken.None);

        raw!.MissingClaims.Should().Equal("gone");
        api.RequestLines[^1].Should().Be($"GET {Claims}?watch=false");
    }

    [Fact]
    public async Task A_fleet_read_lists_the_claims_when_only_a_daemonset_mounts_one()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List())
            .Get(DaemonSets, RecordingKubernetesApi.List(DaemonSet("agent", InstanceA, Claim("gone"))))
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .Get(Events, RecordingKubernetesApi.List())
            .Get(Claims, RecordingKubernetesApi.List());

        var raws = await NewClient().ReadWorkloadsAsync(api.Client(), Ns, [Guid.Parse(InstanceA)], CancellationToken.None);

        raws[Guid.Parse(InstanceA)].MissingClaims.Should().Equal("gone");
        api.RequestLines[^1].Should().Be($"GET {Claims}?watch=false");
    }

    [Fact]
    public async Task A_fleet_read_keeps_the_first_deployment_an_instance_label_names()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(
                Deployment("web-a", InstanceA),
                Deployment("web-a-copy", InstanceA).Replace("\"replicas\":2", "\"replicas\":5", StringComparison.Ordinal)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Get(Jobs, RecordingKubernetesApi.List())
            .Get(Pods, RecordingKubernetesApi.List())
            .Get(Events, RecordingKubernetesApi.List());

        var raws = await NewClient().ReadWorkloadsAsync(api.Client(), Ns, [Guid.Parse(InstanceA)], CancellationToken.None);

        raws[Guid.Parse(InstanceA)].DesiredReplicas.Should().Be(2);
    }

    [Fact]
    public async Task A_fleet_read_logs_each_blipped_list_and_keeps_going()
    {
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web-a", InstanceA)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .Fail(HttpMethod.Get, Jobs, HttpStatusCode.InternalServerError)
            .Fail(HttpMethod.Get, Pods, HttpStatusCode.InternalServerError)
            .Fail(HttpMethod.Get, Events, HttpStatusCode.InternalServerError);

        var raws = await NewClient().ReadWorkloadsAsync(api.Client(), Ns, [Guid.Parse(InstanceA)], CancellationToken.None);

        var a = raws[Guid.Parse(InstanceA)];
        a.Found.Should().BeTrue();
        a.PodsRead.Should().BeFalse();
        a.HasPods.Should().BeFalse();
        a.Events.Should().BeEmpty();
        api.Requests.Should().HaveCount(5);
        _logger.Lines.Should().Equal(
            "Debug 1905449997/FleetJobListFailed: Fleet Job list in reeve blipped; returning statuses with no Jobs. <HttpOperationException>",
            "Debug 1848475581/FleetPodListFailed: Fleet pod list in reeve blipped; returning statuses best-effort. <HttpOperationException>",
            "Debug 1740243848/FleetEventListFailed: Fleet event list in reeve blipped; returning statuses without events. <HttpOperationException>");
    }

    [Fact]
    public async Task A_fleet_read_whose_object_lists_fail_reports_nothing_and_logs_it()
    {
        var api = new RecordingKubernetesApi().Fail(HttpMethod.Get, Deployments, HttpStatusCode.Forbidden);

        var raws = await NewClient().ReadWorkloadsAsync(api.Client(), Ns, [Guid.Parse(InstanceA)], CancellationToken.None);

        raws.Should().BeEmpty();
        api.Requests.Should().ContainSingle();
        _logger.Lines.Should().Equal(
            "Debug 889078485/FleetObjectReadFailed: Fleet read of workload objects in reeve failed; reporting unreachable. <HttpOperationException>");
    }

    [Fact]
    public async Task A_fleet_read_for_no_instances_sends_nothing()
    {
        var api = new RecordingKubernetesApi();

        var raws = await NewClient().ReadWorkloadsAsync(api.Client(), Ns, [], CancellationToken.None);

        raws.Should().BeEmpty();
        api.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_cancelled_workload_read_propagates_from_a_best_effort_list()
    {
        using var cts = new CancellationTokenSource();
        var api = new RecordingKubernetesApi()
            .Get(Deployments, RecordingKubernetesApi.List(Deployment("web", InstanceA)))
            .Get(DaemonSets, RecordingKubernetesApi.List())
            .On(HttpMethod.Get, Jobs, () =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        var act = () => NewClient().ReadWorkloadAsync(api.Client(), Ns, Selector, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Lines.Should().BeEmpty();
    }
}
