using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Providers.Kubernetes.Tests;

internal sealed record RecordedKubernetesRequest(string Method, string Target, string? ContentType, string? Body)
{
    public override string ToString() =>
        Body is null ? $"{Method} {Target}" : $"{Method} {Target} [{ContentType}] {Body}";
}

internal sealed class RecordingKubernetesApi : DelegatingHandler
{
    private readonly Lock _gate = new();
    private readonly List<RecordedKubernetesRequest> _requests = [];
    private readonly List<(HttpMethod Method, string Path, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];

    public IReadOnlyList<RecordedKubernetesRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public IReadOnlyList<string> RequestLines
    {
        get
        {
            var lines = new List<string>();
            foreach (var request in Requests)
            {
                lines.Add(request.ToString());
            }

            return lines;
        }
    }

    public IKubernetes Client() =>
        new k8s.Kubernetes(new KubernetesClientConfiguration { Host = "http://kubernetes.test" }, this);

    public RecordingKubernetesApi On(HttpMethod method, string path, HttpStatusCode status, string body)
    {
        _routes.Add((method, path, _ => Json(status, body)));
        return this;
    }

    public RecordingKubernetesApi On(HttpMethod method, string path, Func<HttpResponseMessage> respond)
    {
        _routes.Add((method, path, _ => respond()));
        return this;
    }

    public RecordingKubernetesApi On(HttpMethod method, string path, Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _routes.Add((method, path, respond));
        return this;
    }

    public static HttpResponseMessage Ok(string body) => Json(HttpStatusCode.OK, body);

    public static HttpResponseMessage Refused(HttpStatusCode status) => Json(status, Status((int)status, "refused"));

    public RecordingKubernetesApi Get(string path, string body) => On(HttpMethod.Get, path, HttpStatusCode.OK, body);

    public RecordingKubernetesApi Fail(HttpMethod method, string path, HttpStatusCode status, string message = "refused") =>
        On(method, path, status, Status((int)status, message));

    public RecordingKubernetesApi Unreachable(HttpMethod method, string path) =>
        On(method, path, () => throw new HttpRequestException("connection refused"));

    public static string Status(int code, string message, string? reason = null) =>
        $$"""{"kind":"Status","apiVersion":"v1","status":"Failure","message":"{{message}}","reason":"{{reason ?? "Refused"}}","code":{{code}}}""";

    public static string List(params string[] items) => $$"""{"metadata":{"resourceVersion":"100"},"items":[{{string.Join(",", items)}}]}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var uri = request.RequestUri!;
        var recorded = new RecordedKubernetesRequest(
            request.Method.Method,
            Uri.UnescapeDataString(uri.PathAndQuery),
            request.Content?.Headers.ContentType?.MediaType,
            body);
        lock (_gate)
        {
            _requests.Add(recorded);
        }

        foreach (var route in _routes)
        {
            if (route.Method == request.Method && string.Equals(route.Path, uri.AbsolutePath, StringComparison.Ordinal))
            {
                var response = route.Respond(request);
                response.RequestMessage = request;
                return response;
            }
        }

        var missing = Json(HttpStatusCode.NotFound, Status(404, $"no route for {request.Method} {uri.AbsolutePath}", "NotFound"));
        missing.RequestMessage = request;
        return missing;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

internal sealed class RecordingObjectClientLogger : ILogger<KubernetesObjectClient>
{
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_gate)
            {
                return [.. _lines];
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var line = $"{logLevel} {eventId.Id}/{eventId.Name}: {formatter(state, exception)}"
            + (exception is null ? string.Empty : $" <{exception.GetType().Name}>");
        lock (_gate)
        {
            _lines.Add(line);
        }
    }
}
