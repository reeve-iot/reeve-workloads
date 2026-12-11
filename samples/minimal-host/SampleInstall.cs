using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Abstractions.Domain.Network;
using Reeve.Workloads.Testing;
using static Reeve.Workloads.Samples.MinimalHost.SampleOutput;

namespace Reeve.Workloads.Samples.MinimalHost;

internal static class SampleInstall
{
    public static async Task<bool> InstallAsync(IHost app, string groupId, string version, Guid groupInstanceId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var requirements = await scope.ServiceProvider.GetRequiredService<IWorkloadRequirementsService>()
            .ForInstallAsync(new WorkloadInstallRequirementsQuery
            {
                GroupId = groupId,
                SourceKey = HostPorts.SourceKey,
                Version = version,
            });

        if (requirements.Read is not { } read)
        {
            Say($"the install has nothing to judge: {requirements.Status} {requirements.Message}");
            return false;
        }

        var installed = await scope.ServiceProvider.GetRequiredService<IWorkloadLifecycleService>()
            .MaterializeAsync(new WorkloadGroupInstall
            {
                GroupInstanceId = groupInstanceId,
                GroupId = groupId,
                SourceKey = HostPorts.SourceKey,
                Version = version,
                AttachmentPins = new Dictionary<string, WorkloadAttachmentPin>(StringComparer.Ordinal),
                RequirementsFingerprint = read.Fingerprint,
            });

        Say($"install outcome {installed.Outcome}");
        return true;
    }

    public static async Task<bool> WatchUntilHealthyAsync(IHost app, InMemoryWorkloadProvider provider, Guid groupInstanceId)
    {
        var printed = new Dictionary<Guid, string>();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        var settled = false;

        while (DateTime.UtcNow < deadline && !settled)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var instances = await scope.ServiceProvider.GetRequiredService<IWorkloadInstanceRepository>()
                .ListByPluginInstanceAsync(groupInstanceId, CancellationToken.None);

            foreach (var instance in instances)
            {
                PrintWhenChanged(printed, provider, instance);

                if (provider.IsTracked(instance.Id))
                {
                    provider.SimulateReady(instance.Id);
                }
            }

            settled = instances.Count > 0 && instances.All(i => i.State == WorkloadInstanceState.Healthy);
            if (!settled)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
            }
        }

        return settled;
    }

    private static void PrintWhenChanged(Dictionary<Guid, string> printed, InMemoryWorkloadProvider provider, WorkloadInstance instance)
    {
        var line = $"{instance.WorkloadId,-4} {instance.State}/{instance.StateReason}"
            + $" applies={provider.ApplyCountFor(instance.Id)}";
        if (printed.GetValueOrDefault(instance.Id) != line)
        {
            printed[instance.Id] = line;
            Say($"  {line}");
        }
    }
}
