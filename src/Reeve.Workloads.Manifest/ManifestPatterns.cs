using System.Text.RegularExpressions;

namespace Reeve.Workloads.Manifest;

internal static partial class ManifestPatterns
{
    [GeneratedRegex("^[a-z0-9-]{1,40}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex SlugPattern { get; }

    [GeneratedRegex("^sha256:[0-9a-f]{64}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex DigestPattern { get; }

    [GeneratedRegex("^(?!.*--)(?=.*[a-z])[a-z0-9](?:[a-z0-9-]{0,13}[a-z0-9])?\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex PortNamePattern { get; }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex EnvNamePattern { get; }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:/-]{0,254}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex ImageRefPattern { get; }

    [GeneratedRegex("^(?:/(?:[^/~]|~0|~1)*)*\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    internal static partial Regex JsonPointerPattern { get; }
}
