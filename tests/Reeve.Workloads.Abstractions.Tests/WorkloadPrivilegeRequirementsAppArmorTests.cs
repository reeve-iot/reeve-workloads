using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class WorkloadPrivilegeRequirementsAppArmorTests
{
    private static WorkloadPrivilegeRequirements Requirements(string? appArmorProfile)
        => new() { Kind = WorkloadKind.SingleNode, AppArmorProfile = appArmorProfile };

    private static WorkloadManifest Workload() => new()
    {
        Id = "w",
        DisplayName = "W",
        Image = new WorkloadImage { Ref = "reg/img", Digest = "sha256:" + new string('a', 64) },
        Kind = WorkloadKind.SingleNode,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
    };

    [Theory]
    [InlineData(null, "reeve-app")]
    [InlineData("reeve-app", "reeve-other")]
    public void A_new_or_different_profile_is_an_escalation(string? before, string after)
        => WorkloadPrivilegeRequirements.Compare(Requirements(before), Requirements(after))
            .Security.Should().Be(RequirementChangeKind.Escalation);

    [Fact]
    public void Dropping_the_profile_is_a_narrowing()
        => WorkloadPrivilegeRequirements.Compare(Requirements("reeve-app"), Requirements(null))
            .Security.Should().Be(RequirementChangeKind.Narrowing);

    [Fact]
    public void A_consent_covers_only_the_profile_it_names_and_the_runtime_default()
    {
        var consented = Requirements("reeve-app");

        consented.Covers(Requirements("reeve-app"), out _).Should().BeTrue();
        consented.Covers(Requirements(null), out _).Should().BeTrue();
        consented.Covers(Requirements("reeve-other"), out var violations).Should().BeFalse();
        violations.Should().ContainSingle().Which.Should().Contain("reeve-other");
        Requirements(null).Covers(Requirements("reeve-app"), out _).Should().BeFalse();
    }

    [Fact]
    public void The_fingerprint_moves_with_the_profile()
    {
        Requirements("reeve-app").Fingerprint().Should().NotBe(Requirements(null).Fingerprint());
        Requirements("reeve-app").Fingerprint().Should().NotBe(Requirements("reeve-other").Fingerprint());
    }

    [Fact]
    public void The_requirements_carry_the_profile_only_where_the_provider_renders_it()
    {
        var resolved = new Dictionary<string, string> { ["security.appArmorProfile"] = " reeve-app " };

        WorkloadPrivilegeRequirements.FromWorkload(Workload(), resolved, StandInProviders.Docker)
            .AppArmorProfile.Should().Be("reeve-app");
        WorkloadPrivilegeRequirements.FromWorkload(Workload(), resolved, StandInProviders.Manual)
            .AppArmorProfile.Should().BeNull();
    }

    [Theory]
    [InlineData(false, "0", true)]
    [InlineData(true, "1000", false)]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    public void Running_as_root_is_read_from_the_resolved_user_not_the_manifests_suggestion(
        bool suggestsRoot, string? operatorUser, bool runsAsRoot)
    {
        var workload = Workload() with { Privileges = new WorkloadPrivileges { RunAsRoot = suggestsRoot } };
        var resolved = new Dictionary<string, string>();
        if (operatorUser is not null)
            resolved["security.runAsUser"] = operatorUser;

        WorkloadPrivilegeRequirements.FromWorkload(workload, resolved, StandInProviders.Docker)
            .RunAsRoot.Should().Be(runsAsRoot);
    }
}
