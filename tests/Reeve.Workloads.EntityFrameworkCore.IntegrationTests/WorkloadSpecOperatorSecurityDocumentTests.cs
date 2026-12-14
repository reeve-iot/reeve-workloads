using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.EntityFrameworkCore.IntegrationTests;

[Collection(WorkloadsStoreCollection.Name)]
public sealed class WorkloadSpecOperatorSecurityDocumentTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static WorkloadDesiredSpec Configured() => CredentialSpecs.Spec() with
    {
        ReadOnlyRootFilesystem = true,
        ScratchMounts =
        [
            new ResolvedScratchMount { MountPath = "/tmp", Size = "64Mi", SizeBytes = 67108864 },
            new ResolvedScratchMount { MountPath = "/run/app", Size = "1Mi", SizeBytes = 1048576 },
        ],
        Privileges = new ResolvedPrivileges { RunAsUser = 1000, RunAsGroup = 2000, FsGroup = 3000 },
    };

    [Fact]
    public async Task The_operators_security_settings_round_trip_through_the_document()
    {
        var store = await postgres.CreateStoreAsync();
        var intent = await WriteAsync(store, Configured());

        var spec = await ReadAsync(store, intent);

        spec.ReadOnlyRootFilesystem.Should().BeTrue();
        spec.ScratchMounts.Should().Equal(Configured().ScratchMounts);
        spec.Privileges!.RunAsUser.Should().Be(1000);
        spec.Privileges.RunAsGroup.Should().Be(2000);
        spec.Privileges.FsGroup.Should().Be(3000);
    }

    [Fact]
    public async Task A_document_of_the_previous_release_reads_back_writable_without_scratch_and_with_its_root_choice()
    {
        var store = await postgres.CreateStoreAsync();
        var intent = await WriteAsync(store, CredentialSpecs.Spec() with { Privileges = new ResolvedPrivileges { RunAsUser = 0 } });
        await using (var seeder = store.NewContext())
        {
            await seeder.Database.ExecuteSqlAsync($"""
                UPDATE workloads.workload_update_intents
                SET target_specs_document = jsonb_set(target_specs_document, ARRAY['Workloads'], (
                    SELECT jsonb_agg(
                        (workload.value - 'ReadOnlyRootFilesystem' - 'ScratchMounts')
                        || jsonb_build_object('Privileges', (workload.value -> 'Privileges') - 'RunAsUser' - 'RunAsGroup')
                        ORDER BY workload.ordinality)
                    FROM jsonb_array_elements(target_specs_document -> 'Workloads') WITH ORDINALITY AS workload(value, ordinality)))
                WHERE id = {intent.Id}
                """);
        }

        var spec = await ReadAsync(store, intent);

        spec.ReadOnlyRootFilesystem.Should().BeFalse();
        spec.ScratchMounts.Should().BeEmpty();
        spec.Privileges!.RunAsUser.Should().Be(0, "the previous release wrote runAsRoot, which still reads as user 0");
    }

    private static async Task<WorkloadDesiredSpec> ReadAsync(WorkloadsStore store, WorkloadUpdateIntent intent)
    {
        await using var reader = store.NewContext();
        var loaded = await reader.WorkloadUpdateIntents.SingleAsync(row => row.Id == intent.Id);
        return loaded.ReadTargetSpecs().Value!["gateway"];
    }

    private static async Task<WorkloadUpdateIntent> WriteAsync(WorkloadsStore store, WorkloadDesiredSpec spec)
    {
        var intent = WorkloadUpdateIntent.Create(Guid.NewGuid(), Guid.NewGuid(), "1.0.0", "2.0.0", Now);
        intent.StageSnapshots(new WorkloadUpdateSnapshots
        {
            TargetSpecs = new Dictionary<string, WorkloadDesiredSpec>(StringComparer.Ordinal) { ["gateway"] = spec },
        }, Now);
        await using var writer = store.NewContext();
        writer.WorkloadUpdateIntents.Add(intent);
        await writer.SaveChangesAsync();
        return intent;
    }
}
