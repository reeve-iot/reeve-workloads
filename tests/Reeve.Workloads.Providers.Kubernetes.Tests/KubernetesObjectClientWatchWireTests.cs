using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.IO;
using System.Net.Http;
using System.Text;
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

    [Fact]
    public async Task A_watch_error_that_only_says_the_version_is_too_old_still_asks_for_a_relist()
    {
        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, ListThenWatch(
                "10",
                """{"type":"ERROR","object":{"kind":"Status","apiVersion":"v1","status":"Failure","message":"too old resource version: 10 (50)","reason":"InternalError","code":500}}"""))
            .On(HttpMethod.Get, DaemonSets, ListThenWatch("20"))
            .On(HttpMethod.Get, Pods, ListThenWatch("30"));

        var (_, fault) = await Drain(new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None));

        fault.Should().BeOfType<WorkloadWatchResourceVersionTooOldException>();
    }

    [Fact]
    public async Task Stopping_early_closes_every_open_watch_stream()
    {
        var streams = new List<OpenWatchStream>();
        Func<HttpRequestMessage, HttpResponseMessage> OpenWatch(string firstLine) => request =>
        {
            if (!Uri.UnescapeDataString(request.RequestUri!.Query).Contains("watch=true", StringComparison.Ordinal))
            {
                return RecordingKubernetesApi.Ok(RecordingKubernetesApi.List());
            }

            var stream = new OpenWatchStream(firstLine);
            lock (streams)
            {
                streams.Add(stream);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        };

        var api = new RecordingKubernetesApi()
            .On(HttpMethod.Get, Deployments, OpenWatch(Line("ADDED", "web", InstanceA, "11")))
            .On(HttpMethod.Get, DaemonSets, OpenWatch(Line("BOOKMARK", string.Empty, null, "21")))
            .On(HttpMethod.Get, Pods, OpenWatch(Line("BOOKMARK", string.Empty, null, "31")));

        var watch = new KubernetesObjectClient(new RecordingObjectClientLogger())
            .WatchWorkloadsAsync(api.Client(), Ns, Selector, CancellationToken.None)
            .GetAsyncEnumerator();
        (await watch.MoveNextAsync()).Should().BeTrue();
        (await watch.MoveNextAsync()).Should().BeTrue();
        watch.Current.Should().Be(WorkloadWatchEvent.Changed(Guid.Parse(InstanceA), "11"));

        await watch.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        List<OpenWatchStream> opened;
        lock (streams)
        {
            opened = [.. streams];
        }

        opened.Should().NotBeEmpty();
        foreach (var stream in opened)
        {
            await stream.Released.WaitAsync(TimeSpan.FromSeconds(30));
        }
    }

    private sealed class OpenWatchStream(string firstLine) : Stream
    {
        private readonly byte[] _first = Encoding.UTF8.GetBytes(firstLine + "\n");
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;

        public Task Released => _released.Task;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < _first.Length)
            {
                var count = Math.Min(buffer.Length, _first.Length - _offset);
                _first.AsMemory(_offset, count).CopyTo(buffer);
                _offset += count;
                return count;
            }

            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = cancellationToken.Register(() => cancelled.TrySetResult());
            await Task.WhenAny(cancelled.Task, _released.Task).ConfigureAwait(false);
            _released.TrySetResult();
            cancellationToken.ThrowIfCancellationRequested();
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _released.TrySetResult();
            base.Dispose(disposing);
        }
    }
}
