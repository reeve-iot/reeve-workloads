using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class WorkloadHealthParser
{
    private const int DefaultHeartbeatSeconds = 30;

    private static readonly HashSet<string> HealthKeys =
        new(StringComparer.Ordinal) { "mode", "heartbeatSeconds", "http", "adapterType" };
    private static readonly HashSet<string> HttpProbeKeys = new(StringComparer.Ordinal) { "port", "livenessPath", "readinessPath" };

    internal static WorkloadHealth Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.health";
        if (!TryGetObject(wl, "health", path, required: true, errs, out var h))
            return new WorkloadHealth { Mode = WorkloadHealthMode.Container };

        RejectUnknownKeys(h, path, HealthKeys, errs);

        var mode = ReadRequiredOpen(h, "mode", $"{path}.mode", errs, ParseHealthMode, WorkloadHealthMode.Container, out var modeRead);

        var httpProbe = ParseHttpProbe(h, path, errs);
        var httpPresent = h.TryGetProperty("http", out var httpKeyEl) && httpKeyEl.ValueKind != JsonValueKind.Null;

        var heartbeat = ReadHeartbeat(h, path, errs);
        var heartbeatSeconds = heartbeat.Seconds;

        if (modeRead && !mode.IsLibraryOwned)
            heartbeatSeconds = ApplyHostModeHeartbeat(heartbeat, path, errs);
        else if (modeRead)
            RejectLibraryModeShape(mode, httpProbe, httpPresent, heartbeat.Present, path, errs);

        if (httpProbe is not null && httpProbe.Port != 0 && !IsValidPort(httpProbe.Port))
            errs.Add(new($"{path}.http.port", $"health.http.port {httpProbe.Port} is out of range (1–65535).", DeploymentValidationCodes.InvalidPort));

        return new WorkloadHealth
        {
            Mode = mode,
            HeartbeatSeconds = heartbeatSeconds,
            Http = httpProbe,
        };
    }

    private readonly record struct Heartbeat(int Seconds, bool Present, bool Valid);

    private static Heartbeat ReadHeartbeat(JsonElement h, string path, List<DeploymentValidationError> errs)
    {
        if (!h.TryGetProperty("heartbeatSeconds", out var hbEl) || hbEl.ValueKind == JsonValueKind.Null)
            return new Heartbeat(0, Present: false, Valid: false);
        if (hbEl.ValueKind == JsonValueKind.Number && hbEl.TryGetInt32(out var hb))
            return new Heartbeat(hb, Present: true, Valid: true);

        errs.Add(new($"{path}.heartbeatSeconds", $"Field 'heartbeatSeconds' must be an integer but was {hbEl.ValueKind}.", DeploymentValidationCodes.WrongType));
        return new Heartbeat(0, Present: true, Valid: false);
    }

    private static int ApplyHostModeHeartbeat(Heartbeat heartbeat, string path, List<DeploymentValidationError> errs)
    {
        if (!heartbeat.Present)
            return DefaultHeartbeatSeconds;
        if (heartbeat.Valid && heartbeat.Seconds <= 0)
            errs.Add(new($"{path}.heartbeatSeconds", $"health.heartbeatSeconds must be > 0 but was {heartbeat.Seconds}.", DeploymentValidationCodes.InvalidHeartbeat));
        return heartbeat.Seconds;
    }

    private static void RejectLibraryModeShape(
        WorkloadHealthMode mode, WorkloadHttpProbe? httpProbe, bool httpPresent, bool heartbeatPresent,
        string path, List<DeploymentValidationError> errs)
    {
        if (mode == WorkloadHealthMode.Http && httpProbe is null)
            errs.Add(new($"{path}.http", "health.mode 'http' requires an 'http' probe object.", DeploymentValidationCodes.InvalidHealthShape));
        if (mode == WorkloadHealthMode.Http && httpProbe is { LivenessPath: null, ReadinessPath: null })
            errs.Add(new($"{path}.http", "health.mode 'http' requires a 'livenessPath', a 'readinessPath' or both: without one nothing is probed.", DeploymentValidationCodes.InvalidHealthShape));
        if (mode == WorkloadHealthMode.Container && httpPresent)
            errs.Add(new($"{path}.http", "health.mode 'container' uses no sub-fields ('http' belongs to http and to a host health mode).", DeploymentValidationCodes.InvalidHealthShape));
        if (heartbeatPresent)
            errs.Add(new($"{path}.heartbeatSeconds", $"health.mode '{mode.Value}' does not use 'heartbeatSeconds' (only a host health mode takes it).", DeploymentValidationCodes.InvalidHealthShape));
    }

    private static WorkloadHttpProbe? ParseHttpProbe(JsonElement healthEl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.http";
        if (!TryGetObject(healthEl, "http", path, required: false, errs, out var http))
            return null;
        RejectUnknownKeys(http, path, HttpProbeKeys, errs);
        return new WorkloadHttpProbe
        {
            Port = ReadRequiredInt(http, "port", $"{path}.port", errs) ?? 0,
            LivenessPath = ReadProbePath(http, "livenessPath", path, errs),
            ReadinessPath = ReadProbePath(http, "readinessPath", path, errs),
        };
    }

    private static string? ReadProbePath(JsonElement http, string field, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.{field}";
        var value = ReadOptionalStringChecked(http, field, path, errs);
        if (value is not null && (value.Length == 0 || value[0] != '/'))
            errs.Add(new(path, $"health.http.{field} '{value}' must start with '/'.", DeploymentValidationCodes.InvalidHealthPath));
        return value;
    }

    private static WorkloadHealthMode? ParseHealthMode(string? s)
        => string.IsNullOrWhiteSpace(s) ? null : new WorkloadHealthMode(s);
}
