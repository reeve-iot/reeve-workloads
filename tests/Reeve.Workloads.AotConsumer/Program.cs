using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.AotConsumer;
using Reeve.Workloads.Core;
using Reeve.Workloads.Core.Providers;
using Reeve.Workloads.Core.Update;
using Reeve.Workloads.Core.Watch;
using Reeve.Workloads.DependencyInjection;

var failures = new List<string>();

using (var engine = Compose(new Dictionary<string, string?>
{
    ["Workloads:Reconciler:StatusResyncSeconds"] = "61",
    ["Workloads:Reconciler:WatchEnabled"] = "false",
    ["Workloads:Reconciler:ReconcileWorkerCount"] = "2",
    ["Workloads:Reconciler:DeployStalledAfterSeconds"] = "601",
    ["Workloads:Watch:DebounceMilliseconds"] = "40",
    ["Workloads:ProviderTimeouts:CallTimeoutSeconds"] = "7",
    ["Workloads:ProviderTimeouts:Enabled"] = "false",
    ["Workloads:UpdateWalk:WorkingTickSeconds"] = "3",
    ["Workloads:UpdateOrchestrator:RollbackTimeout"] = "00:09:00",
    ["Workloads:RetainedScan:ScanIntervalHours"] = "12",
    ["Workloads:Repairs:CrashLoopRestartThreshold"] = "4",
    ["Workloads:UpdateHistory:RetentionDays"] = "30",
    ["Workloads:EngineHosting:LeaderRetryInterval"] = "00:00:02",
    ["Workloads:ProductImages:Components:virtual-devices:Tag"] = "1.2.3",
}))
{
    var reconciler = engine.Provider.GetRequiredService<IOptions<WorkloadReconcilerOptions>>().Value;
    Expect("Workloads:Reconciler:StatusResyncSeconds", reconciler.StatusResyncSeconds, 61);
    Expect("Workloads:Reconciler:WatchEnabled", reconciler.WatchEnabled, false);
    Expect("Workloads:Reconciler:ReconcileWorkerCount", reconciler.ReconcileWorkerCount, 2);
    Expect("Workloads:Reconciler:DeployStalledAfterSeconds", reconciler.DeployStalledAfterSeconds, 601);
    Expect("WatchEnabled()", engine.Builder.WatchEnabled(), false);

    Expect(
        "Workloads:Watch:DebounceMilliseconds",
        engine.Provider.GetRequiredService<IOptions<WorkloadWatchOptions>>().Value.DebounceMilliseconds,
        40);

    var timeouts = engine.Provider.GetRequiredService<IOptions<WorkloadProviderTimeoutOptions>>().Value;
    Expect("Workloads:ProviderTimeouts:CallTimeoutSeconds", timeouts.CallTimeoutSeconds, 7);
    Expect("Workloads:ProviderTimeouts:Enabled", timeouts.Enabled, false);

    Expect(
        "Workloads:UpdateWalk:WorkingTickSeconds",
        engine.Provider.GetRequiredService<IOptions<WorkloadUpdateWalkOptions>>().Value.WorkingTickSeconds,
        3);
    Expect(
        "Workloads:UpdateOrchestrator:RollbackTimeout",
        engine.Provider.GetRequiredService<WorkloadUpdateOrchestratorOptions>().RollbackTimeout,
        TimeSpan.FromMinutes(9));
    Expect(
        "Workloads:RetainedScan:ScanIntervalHours",
        engine.Provider.GetRequiredService<IOptions<WorkloadRetainedScanOptions>>().Value.ScanIntervalHours,
        12);
    Expect(
        "Workloads:Repairs:CrashLoopRestartThreshold",
        engine.Provider.GetRequiredService<IOptions<WorkloadRepairsOptions>>().Value.CrashLoopRestartThreshold,
        4);
    Expect(
        "Workloads:UpdateHistory:RetentionDays",
        engine.Provider.GetRequiredService<IOptions<WorkloadUpdateHistoryOptions>>().Value.RetentionDays,
        30);
    Expect(
        "Workloads:EngineHosting:LeaderRetryInterval",
        engine.Provider.GetRequiredService<IOptions<WorkloadsEngineHostingOptions>>().Value.LeaderRetryInterval,
        TimeSpan.FromSeconds(2));
    Expect(
        "Workloads:ProductImages:Components:virtual-devices:Tag",
        engine.Provider.GetRequiredService<IOptions<ProductImageOptions>>().Value.Get("virtual-devices")?.Tag,
        "1.2.3");

    var providers = engine.Provider.GetRequiredService<IWorkloadProviderRegistry>().RegisteredProviders
        .Select(id => id.Value)
        .Order(StringComparer.Ordinal);
    Expect("registered providers", string.Join(",", providers), "docker,manual");

    Expect(
        "ports on a library default include the clock",
        engine.Builder.FindHostPortsOnLibraryDefaults().Contains(typeof(IWorkloadClock)),
        true);

    var codecs = engine.Provider.GetServices<IWorkloadProviderSettingsCodec>()
        .ToDictionary(codec => codec.Provider.Value, StringComparer.Ordinal);

    using var dockerStored = JsonDocument.Parse(
        """{"socketUri":"unix:///run/docker.sock","registryCredentials":[{"hostPattern":"registry.example.com","username":"reeve","token":"secret"}],"hostOwned":"kept"}""");
    var dockerMasked = codecs["docker"].Mask(dockerStored.RootElement);
    Expect(
        "docker settings: Mask hides the registry token",
        dockerMasked.GetProperty("registryCredentials")[0].GetProperty("token").GetString(),
        WorkloadSecretMask.Sentinel);
    Expect("docker settings: Mask keeps a host key", dockerMasked.GetProperty("hostOwned").GetString(), "kept");
    Expect(
        "docker settings: ResolveMasked restores the registry token",
        codecs["docker"].ResolveMasked(dockerMasked, dockerStored.RootElement)
            .GetProperty("registryCredentials")[0].GetProperty("token").GetString(),
        "secret");

    using var manualStored = JsonDocument.Parse("""{"hostOwned":"kept"}""");
    Expect(
        "manual settings: Mask keeps a host key",
        codecs["manual"].Mask(manualStored.RootElement).GetProperty("hostOwned").GetString(),
        "kept");
}

using (var invalid = Compose(new Dictionary<string, string?> { ["Workloads:EngineHosting:LeadershipProbeInterval"] = "00:00:00" }))
{
    try
    {
        _ = invalid.Provider.GetRequiredService<IOptions<WorkloadsEngineHostingOptions>>().Value;
        failures.Add("Workloads:EngineHosting:LeadershipProbeInterval = 00:00:00 was accepted");
    }
    catch (OptionsValidationException refused)
    {
        Console.WriteLine($"ok   refused: {refused.Message}");
    }
}

foreach (var failure in failures)
{
    Console.Error.WriteLine($"FAIL {failure}");
}

Console.WriteLine(failures.Count == 0 ? "Reeve.Workloads NativeAOT consumer: all checks passed" : $"{failures.Count} check(s) failed");
return failures.Count == 0 ? 0 : 1;

void Expect<T>(string what, T actual, T expected)
{
    if (EqualityComparer<T>.Default.Equals(actual, expected))
    {
        Console.WriteLine($"ok   {what} = {actual}");
    }
    else
    {
        failures.Add($"{what}: expected {expected}, got {actual}");
    }
}

static Composition Compose(Dictionary<string, string?> settings)
{
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    var services = new ServiceCollection().AddLogging();
    var builder = services
        .AddReeveWorkloads(configuration, ports => ports
            .Use<IWorkloadGroupManifestSource, NoManifests>(ServiceLifetime.Singleton)
            .Use<IWorkloadOrchestratorSettingsSource, DefaultSettings>(ServiceLifetime.Singleton))
        .AddEngine()
        .AddManualProvider()
        .AddDockerProvider();
    return new Composition(builder, services.BuildServiceProvider());
}

namespace Reeve.Workloads.AotConsumer
{
    internal sealed record Composition(ReeveWorkloadsBuilder Builder, ServiceProvider Provider) : IDisposable
    {
        public void Dispose() => Provider.Dispose();
    }

    internal sealed class NoManifests : IWorkloadGroupManifestSource
    {
        public Task<AvailableGroupManifestRead> GetAvailableAsync(
            string groupId, CancellationToken cancellationToken = default)
            => Task.FromResult(AvailableGroupManifestRead.Nothing);

        public Task<GroupManifestRead> GetAtVersionAsync(
            string sourceKey, string groupId, string version, CancellationToken cancellationToken = default)
            => Task.FromResult(GroupManifestRead.Absent);
    }

    internal sealed class DefaultSettings : IWorkloadOrchestratorSettingsSource
    {
        public ValueTask<WorkloadOrchestratorSettings> GetAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new WorkloadOrchestratorSettings());
    }
}
