using System;
using System.Collections.Generic;
using System.Linq;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Core.Adoption;

namespace Reeve.Workloads.Providers.Kubernetes.Adoption;

internal static class ForeignVolumeReader
{
    private const int ShortenedLabelLength = 63;

    public static IReadOnlyList<AdoptedVolume> Read(AdoptionCandidate candidate, List<string> failures)
    {
        if (!Guid.TryParse(candidate.InstanceLabel, out var instanceId) || instanceId == Guid.Empty)
        {
            failures.Add($"instance label '{candidate.InstanceLabel}' is not a workload instance id.");
            return [];
        }

        if (candidate.InstallationLabel is null)
        {
            failures.Add($"the objects carry no '{WorkloadResourceLabels.InstallationLabelKey}' label, so they cannot be told from this installation's own.");
            return [];
        }

        var volumes = new List<AdoptedVolume>();
        foreach (var claim in candidate.Resources.Where(r => r.IsPersistentVolumeClaim))
        {
            if (ReadClaim(claim, instanceId, failures) is { } volume)
            {
                volumes.Add(volume);
            }
        }

        return volumes;
    }

    private static AdoptedVolume? ReadClaim(AdoptableResource claim, Guid instanceId, List<string> failures)
    {
        var module = Identity(claim, WorkloadResourceLabels.ModuleLabelKey, failures);
        var workload = Identity(claim, WorkloadResourceLabels.WorkloadLabelKey, failures);
        var volume = Identity(claim, WorkloadResourceLabels.VolumeLabelKey, failures);
        var criticality = Criticality(claim, failures);
        if (string.IsNullOrEmpty(claim.StorageRequest))
        {
            failures.Add($"PVC '{claim.Name}' requests no storage size.");
        }

        if (module is null || workload is null || volume is null || criticality is null
            || string.IsNullOrEmpty(claim.StorageRequest))
        {
            return null;
        }

        return new AdoptedVolume
        {
            GroupId = module,
            WorkloadId = workload,
            SourceWorkloadInstanceId = instanceId,
            Provider = KubernetesProvider.Id,
            Volume = new RetainedVolumeInput
            {
                VolumeId = volume,
                ResourceName = claim.Name,
                VolumeNamingScheme = RetainedVolumeSchemeId.Kubernetes,
                Size = claim.StorageRequest,
                Criticality = criticality.Value,
            },
        };
    }

    private static string? Identity(AdoptableResource claim, string key, List<string> failures)
    {
        if (!claim.Labels.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
        {
            failures.Add($"PVC '{claim.Name}' has no '{key}' label, so its volume cannot be told; copy its data into the new workload's PVC instead.");
            return null;
        }

        if (value.Length >= ShortenedLabelLength)
        {
            failures.Add($"PVC '{claim.Name}' has a shortened '{key}' label, so its volume cannot be told; copy its data into the new workload's PVC instead.");
            return null;
        }

        return value;
    }

    private static VolumeCriticality? Criticality(AdoptableResource claim, List<string> failures)
    {
        claim.Labels.TryGetValue(WorkloadResourceLabels.CriticalityLabelKey, out var value);
        foreach (var criticality in Enum.GetValues<VolumeCriticality>())
        {
            if (string.Equals(value, KubernetesWorkloadRenderer.CriticalityWire(criticality), StringComparison.Ordinal))
            {
                return criticality;
            }
        }

        failures.Add($"PVC '{claim.Name}' has no known '{WorkloadResourceLabels.CriticalityLabelKey}' label.");
        return null;
    }
}
