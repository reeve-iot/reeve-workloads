using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Core;
using Reeve.Workloads.Core.Providers;
using Reeve.Workloads.Core.Update;
using Reeve.Workloads.Core.Watch;
using Reeve.Workloads.DependencyInjection;
using Xunit;

namespace Reeve.Workloads.Composition.Tests;

public sealed class EngineOptionsBindingTests
{
    [Fact]
    public void EveryReconcilerSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:Reconciler:StatusResyncSeconds", "61"),
            ("Workloads:Reconciler:WatchEnabled", "false"),
            ("Workloads:Reconciler:HealthBarrierTimeoutSeconds", "121"),
            ("Workloads:Reconciler:HealthBarrierPollMilliseconds", "501"),
            ("Workloads:Reconciler:HealthBarrierDriveSeconds", "11"),
            ("Workloads:Reconciler:ReconcileWorkerCount", "2"),
            ("Workloads:Reconciler:MaxConcurrentSettling", "3"),
            ("Workloads:Reconciler:RetryBackoffBaseMilliseconds", "1001"),
            ("Workloads:Reconciler:RetryBackoffMaxSeconds", "301"),
            ("Workloads:Reconciler:FleetStatusFreshnessSeconds", "16"),
            ("Workloads:Reconciler:DeployStalledAfterSeconds", "601"));

        provider.GetRequiredService<IOptions<WorkloadReconcilerOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadReconcilerOptions
            {
                StatusResyncSeconds = 61,
                WatchEnabled = false,
                HealthBarrierTimeoutSeconds = 121,
                HealthBarrierPollMilliseconds = 501,
                HealthBarrierDriveSeconds = 11,
                ReconcileWorkerCount = 2,
                MaxConcurrentSettling = 3,
                RetryBackoffBaseMilliseconds = 1001,
                RetryBackoffMaxSeconds = 301,
                FleetStatusFreshnessSeconds = 16,
                DeployStalledAfterSeconds = 601,
            });
    }

    [Fact]
    public void TheWatchDebounce_ArrivesFromConfiguration()
    {
        using var provider = Engine(("Workloads:Watch:DebounceMilliseconds", "40"));

        provider.GetRequiredService<IOptions<WorkloadWatchOptions>>().Value.DebounceMilliseconds.Should().Be(40);
    }

    [Fact]
    public void EveryProviderTimeout_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:ProviderTimeouts:CallTimeoutSeconds", "7"),
            ("Workloads:ProviderTimeouts:MutationTimeoutSeconds", "70"),
            ("Workloads:ProviderTimeouts:Enabled", "false"));

        provider.GetRequiredService<IOptions<WorkloadProviderTimeoutOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadProviderTimeoutOptions { CallTimeoutSeconds = 7, MutationTimeoutSeconds = 70, Enabled = false });
    }

    [Fact]
    public void EveryUpdateWalkSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:UpdateWalk:WorkingTickSeconds", "3"),
            ("Workloads:UpdateWalk:IdleFallbackSeconds", "33"));

        provider.GetRequiredService<IOptions<WorkloadUpdateWalkOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadUpdateWalkOptions { WorkingTickSeconds = 3, IdleFallbackSeconds = 33 });
    }

    [Fact]
    public void EveryUpdateOrchestratorSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:UpdateOrchestrator:HealthGateTimeout", "00:07:00"),
            ("Workloads:UpdateOrchestrator:HealthGateMaximumWait", "03:00:00"),
            ("Workloads:UpdateOrchestrator:RollbackTimeout", "00:09:00"));

        provider.GetRequiredService<WorkloadUpdateOrchestratorOptions>().Should().Be(
            new WorkloadUpdateOrchestratorOptions
            {
                HealthGateTimeout = TimeSpan.FromMinutes(7),
                HealthGateMaximumWait = TimeSpan.FromHours(3),
                RollbackTimeout = TimeSpan.FromMinutes(9),
            });
    }

    [Fact]
    public void EveryRetainedScanSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:RetainedScan:ThresholdDays", "30"),
            ("Workloads:RetainedScan:ScanIntervalHours", "12"));

        provider.GetRequiredService<IOptions<WorkloadRetainedScanOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadRetainedScanOptions { ThresholdDays = 30, ScanIntervalHours = 12 });
    }

    [Fact]
    public void EveryUpdateHistorySetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:UpdateHistory:RetentionDays", "30"),
            ("Workloads:UpdateHistory:SweepIntervalHours", "12"));

        provider.GetRequiredService<IOptions<WorkloadUpdateHistoryOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadUpdateHistoryOptions { RetentionDays = 30, SweepIntervalHours = 12 });
    }

    [Fact]
    public void EveryRepairsSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:Repairs:ScanCadenceSeconds", "121"),
            ("Workloads:Repairs:StuckWarningAfterSeconds", "901"),
            ("Workloads:Repairs:CrashLoopRestartThreshold", "4"),
            ("Workloads:Repairs:CrashLoopWindowSeconds", "902"),
            ("Workloads:Repairs:ParkedWarningAfterSeconds", "903"),
            ("Workloads:Repairs:ManualVersionSkewWarningAfterSeconds", "601"));

        provider.GetRequiredService<IOptions<WorkloadRepairsOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadRepairsOptions
            {
                ScanCadenceSeconds = 121,
                StuckWarningAfterSeconds = 901,
                CrashLoopRestartThreshold = 4,
                CrashLoopWindowSeconds = 902,
                ParkedWarningAfterSeconds = 903,
                ManualVersionSkewWarningAfterSeconds = 601,
            });
    }

    [Fact]
    public void EveryEngineHostingSetting_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:EngineHosting:LeaderRetryInterval", "00:00:02"),
            ("Workloads:EngineHosting:LeadershipProbeInterval", "00:00:03"));

        provider.GetRequiredService<IOptions<WorkloadsEngineHostingOptions>>().Value.Should().BeEquivalentTo(
            new WorkloadsEngineHostingOptions
            {
                LeaderRetryInterval = TimeSpan.FromSeconds(2),
                LeadershipProbeInterval = TimeSpan.FromSeconds(3),
            });
    }

    [Theory]
    [InlineData("00:00:00.099")]
    [InlineData("00:10:00.001")]
    public void AnEngineHostingIntervalOutsideItsRange_IsRefusedOnRead(string interval)
    {
        using var provider = Engine(("Workloads:EngineHosting:LeadershipProbeInterval", interval));

        var read = () => provider.GetRequiredService<IOptions<WorkloadsEngineHostingOptions>>().Value;

        read.Should().Throw<OptionsValidationException>().WithMessage("*LeadershipProbeInterval*");
    }

    [Theory]
    [InlineData("Workloads:Watch:DebounceMilliseconds", "-1")]
    [InlineData("Workloads:ProviderTimeouts:CallTimeoutSeconds", "0")]
    [InlineData("Workloads:RetainedScan:ScanIntervalHours", "169")]
    [InlineData("Workloads:Repairs:CrashLoopRestartThreshold", "0")]
    [InlineData("Workloads:UpdateHistory:RetentionDays", "0")]
    [InlineData("Workloads:UpdateHistory:SweepIntervalHours", "169")]
    public void ASettingOutsideItsRange_IsRefusedOnRead(string key, string value)
    {
        using var provider = Engine((key, value));

        var read = () =>
        {
            _ = provider.GetRequiredService<IOptions<WorkloadWatchOptions>>().Value;
            _ = provider.GetRequiredService<IOptions<WorkloadProviderTimeoutOptions>>().Value;
            _ = provider.GetRequiredService<IOptions<WorkloadRetainedScanOptions>>().Value;
            _ = provider.GetRequiredService<IOptions<WorkloadRepairsOptions>>().Value;
            _ = provider.GetRequiredService<IOptions<WorkloadUpdateHistoryOptions>>().Value;
        };

        read.Should().Throw<OptionsValidationException>().WithMessage($"*{key[(key.LastIndexOf(':') + 1)..]}*");
    }

    [Fact]
    public void AProductImageEntry_ArrivesFromConfiguration()
    {
        using var provider = Engine(
            ("Workloads:ProductImages:Components:virtual-devices:Ref", "registry.example.com/reeve/virtual-devices"),
            ("Workloads:ProductImages:Components:virtual-devices:Tag", "1.2.3"),
            ("Workloads:ProductImages:Components:virtual-devices:Digest", "sha256:abc"));

        provider.GetRequiredService<IOptions<ProductImageOptions>>().Value.Get("virtual-devices").Should().BeEquivalentTo(
            new ProductImageEntry
            {
                Ref = "registry.example.com/reeve/virtual-devices",
                Tag = "1.2.3",
                Digest = "sha256:abc",
            });
    }

    private static ServiceProvider Engine(params (string Key, string Value)[] values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

        return new ServiceCollection()
            .AddReeveWorkloads(configuration)
            .AddEngine()
            .Services
            .BuildServiceProvider();
    }
}
