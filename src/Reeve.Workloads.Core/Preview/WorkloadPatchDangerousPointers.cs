using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts;

namespace Reeve.Workloads.Core.Preview;

/// <summary>Scans a verbatim <c>unsupportedPodPatch</c> body (an RFC 6902 op array) for dangerous JSON pointers
/// and annotates each with Reeve's own words — the backend home of what the host's dialog highlights red. Matches by SEGMENT SHAPE so any container list at any index qualifies. BEST-EFFORT ONLY: <c>KubernetesPatchRevalidator</c> is the enforcement authority. It fail-closes on unknown VOLUME SOURCES, but every pod and container field it guards it guards by name, so a field neither it nor this scan names is both unhighlighted and unenforced — which is how nodeName and the AppArmor surface stayed reachable.</summary>
public static class WorkloadPatchDangerousPointers
{
    private const string SecurityContextSegment = "securityContext";
    private const string CapabilitiesSegment = "capabilities";
    private const string ExplainPrivileged = "runs as root on the node";
    private const string ExplainHostPath = "mounts a host directory";
    private const string ExplainHostPid = "shares the host process namespace";
    private const string ExplainHostIpc = "shares the host IPC namespace";
    private const string ExplainHostNetwork = "shares the host network stack";
    private const string ExplainServiceAccount = "runs as a cluster identity";
    private const string ExplainCapabilitiesAdd = "grants extra Linux capabilities";
    private const string ExplainAllowPrivilegeEscalation = "lets the process gain more privileges than it started with";
    private const string ExplainRunAsUserRoot = "runs the container as UID 0 (root)";
    private const string ExplainAutomountToken = "mounts a service-account token (cluster identity)";
    private const string ExplainShareProcessNamespace = "shares the process namespace across containers";
    private const string ExplainHostPort = "binds a host port";
    private const string ExplainRemoveBaseline = "removes a hardened security baseline (reverts to the insecure default)";
    private const string ExplainRunAsRootAllowed = "stops enforcing non-root, so the container may run as root";
    private const string ExplainSeccompUnconfined = "widens the syscall surface (seccomp Unconfined)";
    private const string ExplainWeakenCapabilitiesDrop = "weakens the drop-ALL capability baseline (regains the default capability set)";
    private const string ExplainServiceAccountToken = "injects a cluster identity via a service-account-token volume source";

    /// <summary>Parses <paramref name="patchBody"/> (an RFC 6902 array as raw JSON) and returns a Reeve-authored
    /// annotation for every op whose <c>path</c> touches a dangerous location. Robust: a malformed body / non-array / an op with no string <c>path</c> simply yields no annotation for that entry — the verbatim body is still shown, this only drives the red highlights.</summary>
    public static IReadOnlyList<DangerousPointerAnnotation> Annotate(string? patchBody)
    {
        if (string.IsNullOrWhiteSpace(patchBody))
        {
            return [];
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(patchBody);
        }
        catch (JsonException)
        {
            return [];
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var collector = new AnnotationCollector();
            foreach (var op in root.EnumerateArray())
            {
                AnnotateOp(op, collector);
            }

            return collector.Annotations;
        }
    }

    private static void AnnotateOp(JsonElement op, AnnotationCollector collector)
    {
        if (!TryReadPointer(op, out var pointer))
        {
            return;
        }

        collector.Add(pointer, Classify(pointer));

        if (IsAddOrReplace(op) && op.TryGetProperty("value", out var valueEl))
        {
            foreach (var valueExplanation in ScanValueForDangers(valueEl))
            {
                collector.Add(pointer, valueExplanation);
            }

            collector.Add(pointer, ClassifyLeafValue(pointer, valueEl, IsReplace(op)));
        }

        if (IsRemove(op))
        {
            collector.Add(pointer, ClassifyBaselineRemoval(pointer));
        }
    }

    private static bool TryReadPointer(JsonElement op, out string pointer)
    {
        pointer = string.Empty;
        if (op.ValueKind != JsonValueKind.Object
            || !op.TryGetProperty("path", out var pathEl)
            || pathEl.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var path = pathEl.GetString();
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        pointer = path;
        return true;
    }

    private sealed class AnnotationCollector
    {
        private readonly HashSet<(string Pointer, string Explanation)> seen = [];

        public List<DangerousPointerAnnotation> Annotations { get; } = [];

        public void Add(string pointer, string? explanation)
        {
            if (explanation is not null && seen.Add((pointer, explanation)))
            {
                Annotations.Add(new DangerousPointerAnnotation { JsonPointer = pointer, Explanation = explanation });
            }
        }
    }

    private static string? Classify(string pointer)
    {
        var segments = DecodeSegments(pointer);
        if (segments.Count == 0)
        {
            return null;
        }

        if (IsPodLevel(segments, "hostPID")) return ExplainHostPid;
        if (IsPodLevel(segments, "hostIPC")) return ExplainHostIpc;
        if (IsPodLevel(segments, "hostNetwork")) return ExplainHostNetwork;
        if (IsPodLevel(segments, "serviceAccountName") || IsPodLevel(segments, "serviceAccount")) return ExplainServiceAccount;

        if (EndsWith(segments, SecurityContextSegment, "privileged")) return ExplainPrivileged;

        if (EndsWith(segments, SecurityContextSegment, "allowPrivilegeEscalation")) return ExplainAllowPrivilegeEscalation;

        if (EndsWith(segments, SecurityContextSegment, CapabilitiesSegment, "add")) return ExplainCapabilitiesAdd;

        if (EndsWith(segments, SecurityContextSegment, "runAsUser")) return ExplainRunAsUserRoot;

        if (segments.Contains("hostPath")) return ExplainHostPath;

        return null;
    }

    private static string? ClassifyLeafValue(string pointer, JsonElement value, bool isReplace)
    {
        var segments = DecodeSegments(pointer);
        if (segments.Count == 0)
        {
            return null;
        }

        return ClassifyPodLevelLeaf(segments, value)
            ?? ClassifyHostPortLeaf(segments, value)
            ?? ClassifySecurityContextLeaf(segments, value)
            ?? ClassifyDropReplacement(segments, value, isReplace);
    }

    private static string? ClassifyPodLevelLeaf(List<string> segments, JsonElement value)
    {
        if (IsPodLevel(segments, "shareProcessNamespace") && IsTrueish(value)) return ExplainShareProcessNamespace;
        if (IsPodLevel(segments, "automountServiceAccountToken") && IsTrueish(value)) return ExplainAutomountToken;

        if ((IsPodLevel(segments, "serviceAccountName") || IsPodLevel(segments, "serviceAccount"))
            && IsNonEmptyString(value))
        {
            return ExplainServiceAccount;
        }

        return null;
    }

    private static string? ClassifyHostPortLeaf(List<string> segments, JsonElement value)
        => segments.Count >= 3
            && string.Equals(segments[^1], "hostPort", StringComparison.Ordinal)
            && string.Equals(segments[^3], "ports", StringComparison.Ordinal)
            && IsNonZeroInt(value)
                ? ExplainHostPort
                : null;

    private static string? ClassifySecurityContextLeaf(List<string> segments, JsonElement value)
    {
        if (EndsWith(segments, SecurityContextSegment, "runAsNonRoot") && value.ValueKind == JsonValueKind.False)
        {
            return ExplainRunAsRootAllowed;
        }

        if (EndsWith(segments, SecurityContextSegment, "seccompProfile", "type")
            && value.ValueKind == JsonValueKind.String
            && !IsConfiningSeccompType(value.GetString()))
        {
            return ExplainSeccompUnconfined;
        }

        if (EndsWith(segments, SecurityContextSegment, CapabilitiesSegment, "drop")
            && value.ValueKind == JsonValueKind.Array
            && !ArrayContainsAll(value))
        {
            return ExplainWeakenCapabilitiesDrop;
        }

        return null;
    }

    private static string? ClassifyDropReplacement(List<string> segments, JsonElement value, bool isReplace)
        => isReplace
            && IsIndex(segments[^1])
            && EndsWithBefore(segments, 1, SecurityContextSegment, CapabilitiesSegment, "drop")
            && !IsAllScalar(value)
                ? ExplainWeakenCapabilitiesDrop
                : null;

    private static bool IsNonEmptyString(JsonElement value)
        => value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(value.GetString());

    private static bool IsNonZeroInt(JsonElement value)
        => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number != 0;

    private static bool IsAllScalar(JsonElement value)
        => value.ValueKind == JsonValueKind.String
           && string.Equals(value.GetString(), "ALL", StringComparison.Ordinal);

    private static bool IsAddOrReplace(JsonElement op)
    {
        if (!op.TryGetProperty("op", out var opEl) || opEl.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var opName = opEl.GetString();
        return string.Equals(opName, "add", StringComparison.Ordinal)
            || string.Equals(opName, "replace", StringComparison.Ordinal);
    }

    private static bool IsReplace(JsonElement op)
        => op.TryGetProperty("op", out var opEl)
           && opEl.ValueKind == JsonValueKind.String
           && string.Equals(opEl.GetString(), "replace", StringComparison.Ordinal);

    private static bool IsRemove(JsonElement op)
        => op.TryGetProperty("op", out var opEl)
           && opEl.ValueKind == JsonValueKind.String
           && string.Equals(opEl.GetString(), "remove", StringComparison.Ordinal);

    private static string? ClassifyBaselineRemoval(string pointer)
    {
        var segments = DecodeSegments(pointer);
        if (segments.Count == 0)
        {
            return null;
        }

        if (EndsWith(segments, SecurityContextSegment)) return ExplainRemoveBaseline;

        if (EndsWith(segments, SecurityContextSegment, CapabilitiesSegment)) return ExplainRemoveBaseline;
        if (EndsWith(segments, SecurityContextSegment, CapabilitiesSegment, "drop")) return ExplainRemoveBaseline;
        if (IsIndex(segments[^1]) && EndsWithBefore(segments, 1, SecurityContextSegment, CapabilitiesSegment, "drop"))
        {
            return ExplainRemoveBaseline;
        }

        if (EndsWith(segments, SecurityContextSegment, "allowPrivilegeEscalation")) return ExplainRemoveBaseline;
        if (EndsWith(segments, SecurityContextSegment, "runAsNonRoot")) return ExplainRemoveBaseline;
        if (EndsWith(segments, SecurityContextSegment, "seccompProfile")) return ExplainRemoveBaseline;

        return null;
    }

    private static List<string> ScanValueForDangers(JsonElement value)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        ScanValueRecursive(value, found, seen);
        return found;
    }

    private static void ScanValueRecursive(JsonElement node, List<string> found, HashSet<string> seen)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in node.EnumerateObject())
                {
                    var explanation = ClassifyValueKey(prop.Name, prop.Value);
                    if (explanation is not null && seen.Add(explanation))
                    {
                        found.Add(explanation);
                    }

                    ScanValueRecursive(prop.Value, found, seen);
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    ScanValueRecursive(item, found, seen);
                }
                break;
        }
    }

    private static string? ClassifyValueKey(string key, JsonElement value)
    {
        switch (key)
        {
            case "hostNetwork" when IsTrueish(value):
                return ExplainHostNetwork;
            case "hostPID" when IsTrueish(value):
                return ExplainHostPid;
            case "hostIPC" when IsTrueish(value):
                return ExplainHostIpc;
            case "privileged" when IsTrueish(value):
                return ExplainPrivileged;
            case "allowPrivilegeEscalation" when IsTrueish(value):
                return ExplainAllowPrivilegeEscalation;
            case "automountServiceAccountToken" when IsTrueish(value):
                return ExplainAutomountToken;
            case "shareProcessNamespace" when IsTrueish(value):
                return ExplainShareProcessNamespace;
            case "serviceAccountName" when IsNonEmptyString(value):
            case "serviceAccount" when IsNonEmptyString(value):
                return ExplainServiceAccount;
            case "runAsUser":
                return ExplainRunAsUserRoot;
            case "hostPath":
                return ExplainHostPath;
            case "hostPort" when IsNonZeroInt(value):
                return ExplainHostPort;
            case CapabilitiesSegment when HasNonEmptyCapabilitiesAdd(value):
                return ExplainCapabilitiesAdd;
            case "runAsNonRoot" when value.ValueKind == JsonValueKind.False:
                return ExplainRunAsRootAllowed;
            case "seccompProfile" when HasNonConfiningSeccompType(value):
                return ExplainSeccompUnconfined;
            case "serviceAccountToken":
                return ExplainServiceAccountToken;
            default:
                return null;
        }
    }

    private static bool IsTrueish(JsonElement value)
        => value.ValueKind != JsonValueKind.False;

    private static bool HasNonEmptyCapabilitiesAdd(JsonElement capabilities)
    {
        if (capabilities.ValueKind != JsonValueKind.Object
            || !capabilities.TryGetProperty("add", out var addEl)
            || addEl.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        return addEl.GetArrayLength() > 0;
    }

    private const string SeccompRuntimeDefault = "RuntimeDefault";
    private const string SeccompLocalhost = "Localhost";

    private static bool IsConfiningSeccompType(string? type)
        => string.Equals(type, SeccompRuntimeDefault, StringComparison.Ordinal)
           || string.Equals(type, SeccompLocalhost, StringComparison.Ordinal);

    private static bool HasNonConfiningSeccompType(JsonElement seccompProfile)
    {
        if (seccompProfile.ValueKind != JsonValueKind.Object
            || !seccompProfile.TryGetProperty("type", out var typeEl)
            || typeEl.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return !IsConfiningSeccompType(typeEl.GetString());
    }

    private static bool ArrayContainsAll(JsonElement array)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), "ALL", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIndex(string segment)
        => segment == "-" || (segment.Length > 0 && segment.All(char.IsAsciiDigit));

    private static bool IsPodLevel(List<string> segments, string field)
    {
        if (segments.Count == 2
            && string.Equals(segments[0], "spec", StringComparison.Ordinal)
            && string.Equals(segments[1], field, StringComparison.Ordinal))
        {
            return true;
        }

        return segments.Count == 4
            && string.Equals(segments[0], "spec", StringComparison.Ordinal)
            && string.Equals(segments[1], "template", StringComparison.Ordinal)
            && string.Equals(segments[2], "spec", StringComparison.Ordinal)
            && string.Equals(segments[3], field, StringComparison.Ordinal);
    }

    private static bool EndsWith(List<string> segments, params string[] tail)
    {
        if (segments.Count < tail.Length)
        {
            return false;
        }

        var offset = segments.Count - tail.Length;
        for (var i = 0; i < tail.Length; i++)
        {
            if (!string.Equals(segments[offset + i], tail[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EndsWithBefore(List<string> segments, int skipTrailing, params string[] tail)
    {
        if (segments.Count < skipTrailing)
        {
            return false;
        }

        return EndsWith(segments.Take(segments.Count - skipTrailing).ToList(), tail);
    }

    private static List<string> DecodeSegments(string pointer)
    {
        var raw = pointer.Split('/');
        var segments = new List<string>(raw.Length);
        for (var i = 1; i < raw.Length; i++)
        {
            segments.Add(raw[i].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));
        }

        return segments;
    }
}
