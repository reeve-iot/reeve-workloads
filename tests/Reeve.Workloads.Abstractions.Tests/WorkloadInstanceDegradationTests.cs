using AwesomeAssertions;
using System.Reflection;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.Entities.Documents;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Providers;
using Xunit;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class WorkloadInstanceDegradationTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = At.AddMinutes(5);

    private static readonly WorkloadFeatureDegradation HttpHealth = new()
    {
        Feature = WorkloadFeature.HttpHealth,
        Reason = WorkloadDegradationReason.ProviderUnsupported,
        Message = "The workload's health is checked over http, which the Docker provider does not support; its health follows the container's state.",
    };

    [Fact]
    public void An_instance_that_never_recorded_a_spec_has_no_degradations()
        => Instance().GetDegradations().Should().BeEmpty();

    [Fact]
    public void The_desired_spec_records_its_hash_and_degradations_and_a_clean_spec_clears_them()
    {
        var instance = Instance();

        instance.SetDesiredSpec(Spec("degraded") with { Degradations = [HttpHealth] }, At);

        instance.DesiredSpecHash.Should().Be("degraded");
        instance.GetDegradations().Should().Equal(HttpHealth);

        instance.SetDesiredSpec(Spec("clean"), Later);

        instance.DesiredSpecHash.Should().Be("clean");
        instance.GetDegradations().Should().BeEmpty();
        instance.DegradationsDocument.Should().BeNull();
    }

    [Fact]
    public void Recording_the_same_spec_again_leaves_the_row_untouched()
    {
        var instance = Instance();
        instance.SetDesiredSpec(Spec("degraded") with { Degradations = [HttpHealth] }, At);

        instance.SetDesiredSpec(Spec("degraded") with { Degradations = [HttpHealth with { }] }, Later);

        instance.UpdatedAtUtc.Should().Be(At);
    }

    [Fact]
    public void Recording_degradations_leaves_the_desired_hash_alone()
    {
        var instance = Instance();
        instance.SetDesiredSpec(Spec("applied"), At);

        instance.RecordDegradations(Spec("other") with { Degradations = [HttpHealth] }, Later);

        instance.DesiredSpecHash.Should().Be("applied");
        instance.GetDegradations().Should().Equal(HttpHealth);
        instance.UpdatedAtUtc.Should().Be(Later);
    }

    [Fact]
    public void A_stored_entry_this_build_cannot_read_is_replaced_instead_of_stopping_the_apply()
    {
        var instance = Instance();
        typeof(WorkloadInstance)
            .GetProperty(nameof(WorkloadInstance.DegradationsDocument), BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(instance, new WorkloadDegradationsDocument
            {
                Entries = [new SpecDegradationDocument { Feature = "TeleportReplicas", Reason = "ProviderUnsupported", Message = "?" }],
            });

        instance.SetDesiredSpec(Spec("degraded") with { Degradations = [HttpHealth] }, Later);

        instance.GetDegradations().Should().Equal(HttpHealth);
    }

    private static readonly WorkloadFeatureDegradation Unbounded = new()
    {
        Feature = WorkloadFeature.UnboundedResources,
        Reason = WorkloadDegradationReason.ResourceQuota,
        Message = "The namespace's resource quota requires values; the provider set requests.cpu 10m.",
    };

    [Fact]
    public void Apply_entries_survive_the_spec_being_recorded_again()
    {
        var instance = Instance();
        instance.RecordApplyDegradations([Unbounded], At);

        instance.RecordDegradations(Spec("in-sync") with { Degradations = [HttpHealth] }, Later);

        instance.GetDegradations().Should().Equal(HttpHealth, Unbounded);

        instance.RecordDegradations(Spec("in-sync"), Later);

        instance.GetDegradations().Should().Equal(Unbounded);
    }

    [Fact]
    public void An_apply_without_degradations_clears_the_apply_entries_and_keeps_the_spec_entries()
    {
        var instance = Instance();
        instance.RecordDegradations(Spec("degraded") with { Degradations = [HttpHealth] }, At);
        instance.RecordApplyDegradations([Unbounded], At);

        instance.RecordApplyDegradations([], Later);

        instance.GetDegradations().Should().Equal(HttpHealth);
        instance.UpdatedAtUtc.Should().Be(Later);
    }

    [Fact]
    public void Recording_the_same_apply_entries_again_leaves_the_row_untouched()
    {
        var instance = Instance();
        instance.RecordApplyDegradations([Unbounded], At);

        instance.RecordApplyDegradations([Unbounded with { }], Later);

        instance.UpdatedAtUtc.Should().Be(At);
    }

    [Fact]
    public void Clearing_both_kinds_leaves_no_document()
    {
        var instance = Instance();
        instance.RecordApplyDegradations([Unbounded], At);

        instance.RecordApplyDegradations([], Later);

        instance.DegradationsDocument.Should().BeNull();
    }

    [Fact]
    public void A_stored_document_without_the_apply_flag_reads_as_spec_entries()
    {
        var instance = Instance();
        typeof(WorkloadInstance)
            .GetProperty(nameof(WorkloadInstance.DegradationsDocument), BindingFlags.Instance | BindingFlags.Public)!
            .SetValue(instance, System.Text.Json.JsonSerializer.Deserialize<WorkloadDegradationsDocument>(
                """{"entries":[{"feature":"HttpHealth","reason":"ProviderUnsupported","message":"m"}]}""",
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        instance.RecordApplyDegradations([Unbounded], Later);
        instance.RecordDegradations(Spec("clean"), Later);

        instance.GetDegradations().Should().Equal(Unbounded);
    }

    private static WorkloadInstance Instance() => WorkloadInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "zwave", "gateway", At);

    private static WorkloadDesiredSpec Spec(string hash) => new()
    {
        GroupInstanceId = Guid.NewGuid(),
        GroupId = "zwave",
        WorkloadId = "gateway",
        InstanceId = Guid.NewGuid(),
        Inst8 = "11111111",
        Provider = WorkloadProviderId.Parse("docker"),
        ResourceName = "reeve-gateway",
        SecretName = "reeve-gateway-secret",
        Labels = new Dictionary<string, string>(),
        Image = "registry.example.com/acme/zwave@sha256:deadbeef",
        Kind = WorkloadKind.Service,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = hash,
    };
}
