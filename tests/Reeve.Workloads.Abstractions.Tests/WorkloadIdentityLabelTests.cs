using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class WorkloadIdentityLabelTests
{
    private static readonly Guid FirstInstance = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid SecondInstance = Guid.Parse("99999999-2222-3333-4444-555555555555");

    private static IReadOnlyDictionary<string, string> Labels(
        Guid instanceId, string? workloadId, string? moduleId, string specHash = "abc")
        => DefaultWorkloadResourceNamer.Instance.Labels(new WorkloadLabelSubject
        {
            InstanceId = instanceId,
            InstallationId = "install-1",
            SpecHash = specHash,
            WorkloadId = workloadId,
            ModuleId = moduleId,
        });

    [Fact]
    public void The_workload_and_module_labels_are_the_same_on_every_redeploy_while_the_instance_label_changes()
    {
        var first = Labels(FirstInstance, "media-plane", "com.reeve.media-plane", "hash-1");
        var second = Labels(SecondInstance, "media-plane", "com.reeve.media-plane", "hash-2");

        first[WorkloadResourceLabels.WorkloadLabelKey].Should().Be("media-plane").And.Be(second[WorkloadResourceLabels.WorkloadLabelKey]);
        first[WorkloadResourceLabels.ModuleLabelKey].Should().Be("com-reeve-media-plane").And.Be(second[WorkloadResourceLabels.ModuleLabelKey]);
        first[WorkloadResourceLabels.InstanceLabelKey].Should().NotBe(second[WorkloadResourceLabels.InstanceLabelKey]);
    }

    [Theory]
    [InlineData("Plugin Pool/Main", "plugin-pool-main")]
    [InlineData("matter_adapter", "matter-adapter")]
    [InlineData("---", "x")]
    public void Values_are_normalised_into_legal_label_values(string raw, string expected)
    {
        var labels = Labels(FirstInstance, raw, raw);

        labels[WorkloadResourceLabels.WorkloadLabelKey].Should().Be(expected);
        labels[WorkloadResourceLabels.ModuleLabelKey].Should().Be(expected);
    }

    [Fact]
    public void A_value_longer_than_a_label_allows_is_shortened_deterministically_and_stays_legal()
    {
        var longId = "com.reeve." + new string('a', 80) + ".module";

        var first = Labels(FirstInstance, longId, longId);
        var second = Labels(SecondInstance, longId, longId);

        var value = first[WorkloadResourceLabels.ModuleLabelKey];
        value.Length.Should().BeLessThanOrEqualTo(63);
        value.Should().MatchRegex("^[a-z0-9]([-a-z0-9]*[a-z0-9])?$");
        second[WorkloadResourceLabels.ModuleLabelKey].Should().Be(value);
    }

    [Fact]
    public void A_subject_without_the_ids_stamps_neither_label()
    {
        var labels = Labels(FirstInstance, null, " ");

        labels.Should().NotContainKey(WorkloadResourceLabels.WorkloadLabelKey);
        labels.Should().NotContainKey(WorkloadResourceLabels.ModuleLabelKey);
    }

    [Fact]
    public void The_instance_selector_that_adoption_drift_and_teardown_use_is_untouched()
    {
        DefaultWorkloadResourceNamer.Instance.InstanceSelectorLabels(FirstInstance)
            .Should().Equal(new Dictionary<string, string> { [WorkloadResourceLabels.InstanceLabelKey] = FirstInstance.ToString("D") });
    }
}
