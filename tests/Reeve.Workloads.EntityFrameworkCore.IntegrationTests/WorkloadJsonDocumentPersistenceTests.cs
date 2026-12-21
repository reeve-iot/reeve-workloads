using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Abstractions.Domain.Network;

namespace Reeve.Workloads.EntityFrameworkCore.IntegrationTests;

[Collection(WorkloadsStoreCollection.Name)]
public sealed class WorkloadJsonDocumentPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 29, 10, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture postgres;

    public WorkloadJsonDocumentPersistenceTests(PostgresFixture postgres) => this.postgres = postgres;

    [Fact]
    public async Task An_instance_reads_back_every_document_it_wrote()
    {
        var store = await postgres.CreateStoreAsync();
        var instance = WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "matter", "matter-server", Now);
        instance.SetResolvedParameters(new Dictionary<string, string?> { ["port"] = "5540", ["token"] = null }, Now);
        instance.CompleteScanRun(["node-b", "node-a"], Now);
        instance.SnapshotRetainedVolumes(
        [
            new RetainedVolumeSnapshotItem
            {
                VolumeId = "state",
                ResourceName = "reeve-matter-1234abcd-state",
                VolumeNamingScheme = RetainedVolumeSchemeId.Docker,
                Size = "1Gi",
                Criticality = VolumeCriticality.Recoverable,
                Description = "Fabric state",
            },
        ], Now);

        await using (var writer = store.NewContext())
        {
            writer.WorkloadInstances.Add(instance);
            await writer.SaveChangesAsync();
        }

        await using var reader = store.NewContext();
        var loaded = await reader.WorkloadInstances.SingleAsync(row => row.Id == instance.Id);

        loaded.ParametersDocument.Should().BeEquivalentTo(instance.ParametersDocument);
        loaded.LastScanFailedNodes.Should().Equal("node-b", "node-a");
        loaded.RetainedVolumesSnapshotDocument.Should().BeEquivalentTo(instance.RetainedVolumesSnapshotDocument);
    }

    [Fact]
    public async Task An_instance_reads_back_the_degradations_of_its_spec_and_of_its_apply()
    {
        var store = await postgres.CreateStoreAsync();
        var instance = WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "matter", "matter-server", Now);
        var fromSpec = new Abstractions.Domain.DesiredSpec.WorkloadFeatureDegradation
        {
            Feature = Abstractions.Providers.WorkloadFeature.HttpHealth,
            Reason = Abstractions.Domain.DesiredSpec.WorkloadDegradationReason.ProviderUnsupported,
            Message = "health follows the container's state",
        };
        var fromApply = new Abstractions.Domain.DesiredSpec.WorkloadFeatureDegradation
        {
            Feature = Abstractions.Providers.WorkloadFeature.UnboundedResources,
            Reason = Abstractions.Domain.DesiredSpec.WorkloadDegradationReason.ResourceQuota,
            Message = "the provider set requests.cpu 10m",
        };
        instance.RecordDegradations(DesiredSpecWith(fromSpec), Now);
        instance.RecordApplyDegradations([fromApply], Now);

        await using (var writer = store.NewContext())
        {
            writer.WorkloadInstances.Add(instance);
            await writer.SaveChangesAsync();
        }

        await using var reader = store.NewContext();
        var loaded = await reader.WorkloadInstances.SingleAsync(row => row.Id == instance.Id);

        loaded.GetDegradations().Should().Equal(fromSpec, fromApply);
        loaded.DegradationsDocument!.Entries.Select(entry => entry.AtApply).Should().Equal(null, true);
    }

    [Fact]
    public async Task A_degradation_stored_without_the_apply_key_reads_back_as_an_entry_of_the_spec()
    {
        var store = await postgres.CreateStoreAsync();
        var instance = WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "matter", "matter-server", Now);
        var fromSpec = new Abstractions.Domain.DesiredSpec.WorkloadFeatureDegradation
        {
            Feature = Abstractions.Providers.WorkloadFeature.HttpHealth,
            Reason = Abstractions.Domain.DesiredSpec.WorkloadDegradationReason.ProviderUnsupported,
            Message = "health follows the container's state",
        };
        var fromApply = new Abstractions.Domain.DesiredSpec.WorkloadFeatureDegradation
        {
            Feature = Abstractions.Providers.WorkloadFeature.UnboundedResources,
            Reason = Abstractions.Domain.DesiredSpec.WorkloadDegradationReason.ResourceQuota,
            Message = "the provider set requests.cpu 10m",
        };
        instance.RecordDegradations(DesiredSpecWith(fromSpec), Now);
        await using (var writer = store.NewContext())
        {
            writer.WorkloadInstances.Add(instance);
            await writer.SaveChangesAsync();
        }

        await using (var seeder = store.NewContext())
        {
            await seeder.Database.ExecuteSqlAsync($"""
                UPDATE workloads.workload_instances
                SET degradations_document = jsonb_set(degradations_document, ARRAY['Entries'], (
                    SELECT jsonb_agg(entry.value - 'AtApply' ORDER BY entry.ordinality)
                    FROM jsonb_array_elements(degradations_document -> 'Entries') WITH ORDINALITY AS entry(value, ordinality)))
                WHERE id = {instance.Id}
                """);
        }

        await using (var reader = store.NewContext())
        {
            var loaded = await reader.WorkloadInstances.SingleAsync(row => row.Id == instance.Id);
            loaded.DegradationsDocument!.Entries.Should().ContainSingle().Which.AtApply.Should().BeNull();
            loaded.RecordApplyDegradations([fromApply], Now);
            loaded.RecordDegradations(DesiredSpecWith(fromSpec), Now);
            loaded.GetDegradations().Should().Equal(fromSpec, fromApply);
        }
    }

    private static Abstractions.Domain.DesiredSpec.WorkloadDesiredSpec DesiredSpecWith(
        Abstractions.Domain.DesiredSpec.WorkloadFeatureDegradation degradation) => new()
    {
        GroupInstanceId = Guid.NewGuid(),
        GroupId = "matter",
        WorkloadId = "matter-server",
        InstanceId = Guid.NewGuid(),
        Inst8 = "11111111",
        Provider = WorkloadProviderId.Parse("docker"),
        ResourceName = "reeve-matter",
        SecretName = "reeve-matter-secret",
        Labels = new Dictionary<string, string>(),
        Image = "registry.example.com/acme/matter@sha256:deadbeef",
        Kind = WorkloadKind.Service,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "hash",
        Degradations = [degradation],
    };

    [Fact]
    public async Task An_instance_with_nothing_recorded_reads_back_no_documents()
    {
        var store = await postgres.CreateStoreAsync();
        var instance = WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "matter", "matter-server", Now);

        await using (var writer = store.NewContext())
        {
            writer.WorkloadInstances.Add(instance);
            await writer.SaveChangesAsync();
        }

        await using var reader = store.NewContext();
        var loaded = await reader.WorkloadInstances.SingleAsync(row => row.Id == instance.Id);

        loaded.ParametersDocument.Should().BeNull();
        loaded.LastScanFailedNodes.Should().BeNull();
        loaded.RetainedVolumesSnapshotDocument.Should().BeNull();
    }

    [Fact]
    public async Task Clearing_a_document_is_written_as_a_null()
    {
        var store = await postgres.CreateStoreAsync();
        var instance = WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "matter", "matter-server", Now);
        instance.SetResolvedParameters(new Dictionary<string, string?> { ["port"] = "5540" }, Now);

        await using (var writer = store.NewContext())
        {
            writer.WorkloadInstances.Add(instance);
            await writer.SaveChangesAsync();
            instance.SetResolvedParameters(null, Now.AddMinutes(1));
            await writer.SaveChangesAsync();
        }

        await using var reader = store.NewContext();
        var loaded = await reader.WorkloadInstances.SingleAsync(row => row.Id == instance.Id);

        loaded.ParametersDocument.Should().BeNull();
        loaded.GetResolvedParameters().Should().BeEmpty();
    }
}
