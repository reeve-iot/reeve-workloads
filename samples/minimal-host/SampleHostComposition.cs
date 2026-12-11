using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.DependencyInjection;
using Reeve.Workloads.Testing;
using static Reeve.Workloads.Samples.MinimalHost.SampleOutput;

namespace Reeve.Workloads.Samples.MinimalHost;

internal static class SampleHostComposition
{
    public static IHost Build(
        string[] args,
        SampleSettings settings,
        InMemoryWorkloadProvider provider,
        InMemoryManifestSource manifests)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Workloads:Reconciler:HealthBarrierTimeoutSeconds"] = "5",
            ["Workloads:Reconciler:HealthBarrierDriveSeconds"] = "5",
            ["Workloads:Reconciler:HealthBarrierPollMilliseconds"] = "50",
        });

        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("Reeve.Workloads", LogLevel.Information);

        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IWorkloadProvider>(provider);

        var workloads = builder.Services
            .AddReeveWorkloads(builder.Configuration, ports => ports
                .Use<IWorkloadGroupManifestSource>(_ => manifests, ServiceLifetime.Singleton)
                .Use<IWorkloadOrchestratorSettingsSource>(
                    _ => new JsonFileSettingsSource(builder.Configuration["MinimalHost:SettingsFile"] ?? "workload-settings.json"),
                    ServiceLifetime.Singleton))
            .AddEngine()
            .AddEntityFrameworkStores(options => UseStore(options, settings.Postgres))
            .ValidateHostPorts();

        Say("ports standing on a library default:");
        foreach (var port in workloads.FindHostPortsOnLibraryDefaults().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            Say($"  {port.Name}");
        }

        return builder.Build();
    }

    private static void UseStore(DbContextOptionsBuilder options, string? postgres)
    {
        if (postgres is null)
        {
            options.UseInMemoryDatabase("minimal-host");
        }
        else
        {
            options.UseNpgsql(postgres);
        }
    }
}
