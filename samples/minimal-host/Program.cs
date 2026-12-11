using Microsoft.Extensions.Hosting;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.DependencyInjection;
using Reeve.Workloads.Samples.MinimalHost;
using Reeve.Workloads.Testing;
using Manifests = Reeve.Workloads.DeploymentFixtures.DeploymentManifestBuilder;
using static Reeve.Workloads.Samples.MinimalHost.SampleOutput;

var settings = SampleSettings.From(args);

const string GroupId = "acme.stack";
const string Version = "1.0.0";

Say($"store         {(settings.Postgres is null ? "Entity Framework InMemory (no server, no schema, no migrations)" : "PostgreSQL")}");
Say($"engine        {(settings.RunTheEngine ? "will be started (RunReeveWorkloadsAsync)" : "will NOT be started (--no-engine)")}");

var provider = new InMemoryWorkloadProvider(new WorkloadProviderDescriptor
{
    Id = WorkloadProviderId.Parse("in-memory"),
    Materializes = true,
});
var manifests = new InMemoryManifestSource();

var app = SampleHostComposition.Build(args, settings, provider, manifests);

if (settings.RunTheEngine)
{
    await app.Services.RunReeveWorkloadsAsync(runMigrations: settings.Postgres is not null);
    Say("engine started");
}

await app.StartAsync();

if (!settings.RunTheEngine)
{
    Say("application started with no engine — the start guard has had its say");
    await app.WaitForShutdownAsync();
    Say("the process stopped itself. A host that composes the engine and never runs it does not boot green.");
    return 1;
}

manifests.Publish(GroupId, Version, Manifests.Manifest(Manifests.Workload("db"), Manifests.Workload("api")));

var groupInstanceId = Guid.NewGuid();
Say($"installing {GroupId} {Version} as {groupInstanceId}");

if (!await SampleInstall.InstallAsync(app, GroupId, Version, groupInstanceId))
{
    await app.StopAsync();
    return 1;
}

Say("install done — watching the rows settle");

var settled = await SampleInstall.WatchUntilHealthyAsync(app, provider, groupInstanceId);

Say(settled
    ? "every workload of the module is Healthy — the engine deployed them, and nothing here drove it"
    : "the workloads did not all reach Healthy within 30s; the lines above are how far they got");

await app.StopAsync();
Say("stopped. The engine drained its units and resigned its leadership before this line returned.");

return settled ? 0 : 1;
