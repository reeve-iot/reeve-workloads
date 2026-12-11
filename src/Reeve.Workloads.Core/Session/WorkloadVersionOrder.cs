namespace Reeve.Workloads.Core.Session;

/// <summary>Whether a running version is strictly older than an installed one, by semantic version where both
/// sides parse and ordinally where they do not. Unknown on either side is not a skew.</summary>
/// <remarks>The parse is deliberately lenient in two ways: a leading <c>v</c> is dropped and build metadata after <c>+</c> is ignored, because
/// a tag and a manifest routinely disagree on both and neither disagreement is a skew.</remarks>
public static class WorkloadVersionOrder
{
    /// <summary>True when <paramref name="runningVersion"/> is strictly below
    /// <paramref name="installedVersion"/>. Either side blank or null is false: unknown is not older.</summary>
    public static bool IsOlder(string? runningVersion, string? installedVersion)
        => !string.IsNullOrWhiteSpace(runningVersion)
            && !string.IsNullOrWhiteSpace(installedVersion)
            && Compare(runningVersion, installedVersion) < 0;

    /// <summary>Semantic order where both parse; a parseable version outranks an unparseable one; two
    /// unparseable tokens fall back to ordinal so the order is at least total and stable.</summary>
    public static int Compare(string? left, string? right)
    {
        var leftOk = TryParse(left, out var leftVersion);
        var rightOk = TryParse(right, out var rightVersion);

        if (leftOk && rightOk)
        {
            return leftVersion.CompareTo(rightVersion);
        }

        if (leftOk)
        {
            return 1;
        }

        if (rightOk)
        {
            return -1;
        }

        return string.CompareOrdinal(left ?? string.Empty, right ?? string.Empty);
    }

    private static bool TryParse(string? value, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var core = SplitPrerelease(WithoutBuildMetadata(WithoutLeadingV(value.Trim())), out var prerelease);
        return TryParseNumbers(core, prerelease, out version);
    }

    private static string WithoutLeadingV(string value)
        => value[0] is 'v' or 'V' ? value[1..] : value;

    private static string WithoutBuildMetadata(string value)
    {
        var plus = value.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? value[..plus] : value;
    }

    private static string SplitPrerelease(string value, out string? prerelease)
    {
        prerelease = null;
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return value;
        }

        var tail = value[(dash + 1)..];
        prerelease = tail.Length == 0 ? null : tail;
        return value[..dash];
    }

    private static bool TryParseNumbers(string core, string? prerelease, out SemanticVersion version)
    {
        version = default;
        var parts = core.Split('.');
        if (parts.Length is 0 or > 3)
        {
            return false;
        }

        if (!TryReadNumber(parts[0], out var major))
        {
            return false;
        }

        var minor = 0;
        if (parts.Length >= 2 && !TryReadNumber(parts[1], out minor))
        {
            return false;
        }

        var patch = 0;
        if (parts.Length >= 3 && !TryReadNumber(parts[2], out patch))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, prerelease);
        return true;
    }

    private static bool TryReadNumber(string part, out int number)
        => int.TryParse(part, out number) && number >= 0;

    private readonly record struct SemanticVersion(int Major, int Minor, int Patch, string? Prerelease)
        : IComparable<SemanticVersion>
    {
        public int CompareTo(SemanticVersion other)
        {
            var byMajor = Major.CompareTo(other.Major);
            if (byMajor != 0)
            {
                return byMajor;
            }

            var byMinor = Minor.CompareTo(other.Minor);
            if (byMinor != 0)
            {
                return byMinor;
            }

            var byPatch = Patch.CompareTo(other.Patch);
            if (byPatch != 0)
            {
                return byPatch;
            }

            var leftIsRelease = string.IsNullOrEmpty(Prerelease);
            var rightIsRelease = string.IsNullOrEmpty(other.Prerelease);
            if (leftIsRelease && rightIsRelease)
            {
                return 0;
            }

            if (leftIsRelease)
            {
                return 1;
            }

            if (rightIsRelease)
            {
                return -1;
            }

            return string.CompareOrdinal(Prerelease, other.Prerelease);
        }
    }
}
