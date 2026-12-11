namespace Reeve.Workloads.Samples.MinimalHost;

internal sealed record SampleSettings(bool RunTheEngine, string? Postgres)
{
    public static SampleSettings From(string[] args)
    {
        var runTheEngine = !(args.Contains("--no-engine", StringComparer.Ordinal)
            || string.Equals(Environment.GetEnvironmentVariable("MINIMAL_HOST_NO_ENGINE"), "1", StringComparison.Ordinal));

        var postgres = ValueAfter(args, "--postgres") ?? Environment.GetEnvironmentVariable("MINIMAL_HOST_POSTGRES");

        return new SampleSettings(runTheEngine, postgres);
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var at = Array.IndexOf(args, flag);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
