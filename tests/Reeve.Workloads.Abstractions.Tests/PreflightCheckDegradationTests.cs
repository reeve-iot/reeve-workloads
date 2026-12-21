using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;
using Xunit;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class PreflightCheckDegradationTests
{
    [Fact]
    public void A_degradation_that_costs_function_is_a_warning_named_after_its_feature()
    {
        var check = PreflightCheck.ForDegradation(new WorkloadFeatureDegradation
        {
            Feature = WorkloadFeature.ScanPerNode,
            Reason = WorkloadDegradationReason.ProviderUnsupported,
            Message = "the scan is skipped",
        });

        check.Id.Should().Be(PreflightCheck.DegradationIdPrefix + WorkloadFeatures.Wire(WorkloadFeature.ScanPerNode));
        check.Passed.Should().BeFalse();
        check.Severity.Should().Be(PreflightSeverity.Warning);
        check.Message.Should().Be("the scan is skipped");
    }

    [Fact]
    public void A_degradation_that_costs_only_performance_is_a_passing_note()
    {
        var check = PreflightCheck.ForDegradation(new WorkloadFeatureDegradation
        {
            Feature = WorkloadFeature.UnboundedResources,
            Reason = WorkloadDegradationReason.ResourceQuota,
            Message = "the provider set requests.cpu 10m",
        });

        check.Id.Should().Be("feature-degraded:resources.unbounded");
        check.Passed.Should().BeTrue();
    }
}
