using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using k8s;
using k8s.Models;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static partial class KubernetesApplyErrors
{
    private const int SummaryLength = 500;

    [GeneratedRegex("conflicts? with \"(?<mgr>[^\"]+)\"", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConflictManagerPattern { get; }

    public static string? ConflictingFieldManager(string? statusBody)
    {
        if (string.IsNullOrWhiteSpace(statusBody))
        {
            return null;
        }

        var match = ConflictManagerPattern.Match(StatusMessage(statusBody) ?? statusBody);
        return match.Success ? match.Groups["mgr"].Value : null;
    }

    public static bool ConflictsOnlyWith(string? statusBody, string fieldManager)
    {
        if (string.IsNullOrWhiteSpace(statusBody))
        {
            return false;
        }

        var managers = ConflictManagerPattern.Matches(StatusMessage(statusBody) ?? statusBody)
            .Select(match => match.Groups["mgr"].Value)
            .ToList();
        return managers.Count > 0 && managers.TrueForAll(manager => string.Equals(manager, fieldManager, StringComparison.Ordinal));
    }

    public static bool IsPermanentRejection(HttpStatusCode? status) =>
        status is { } code
        && (int)code is >= 400 and < 500
        && code is not (HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.Unauthorized
            or HttpStatusCode.NotFound);

    public static string Summarize(string body) =>
        StatusMessage(body) ?? (body.Length > SummaryLength ? body[..SummaryLength] : body);

    private static string? StatusMessage(string body)
    {
        try
        {
            var status = KubernetesJson.Deserialize<V1Status>(body);
            if (!string.IsNullOrEmpty(status?.Message))
            {
                return status.Message;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }
}
