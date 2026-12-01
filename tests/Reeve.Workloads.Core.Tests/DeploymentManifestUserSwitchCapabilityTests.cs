using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests;

public sealed class DeploymentManifestUserSwitchCapabilityTests
{
    private static readonly IReadOnlyList<IWorkloadExtensionValidator> NoValidators = [];

    private static JsonElement Manifest(string privilegesJson)
    {
        var json = $$"""
        {
          "schemaVersion": 1,
          "workloads": [
            {
              "id": "w",
              "displayName": "W",
              "image": { "ref": "r", "digest": "sha256:0000000000000000000000000000000000000000000000000000000000000000" },
              "kind": "single-node",
              "privileges": {{privilegesJson}},
              "health": { "mode": "container" },
              "extensions": { "reeve": { "protocol": { "version": "1", "minSupported": "1" } } }
            }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void A_root_workload_may_add_SETUID_and_SETGID()
    {
        var parsed = DeploymentManifestParser.Parse(
            Manifest("""{ "runAsRoot": true, "capabilities": ["NET_ADMIN", "NET_RAW", "SETUID", "SETGID"] }"""),
            NoValidators, out var errors);

        errors.Should().BeEmpty();
        parsed!.Workloads.Single().Privileges!.Capabilities.Should().Equal(
            WorkloadCapability.NetAdmin, WorkloadCapability.NetRaw, WorkloadCapability.SetUid, WorkloadCapability.SetGid);
    }

    [Theory]
    [InlineData("""{ "capabilities": ["SETUID"] }""", "SETUID")]
    [InlineData("""{ "capabilities": ["SETGID"] }""", "SETGID")]
    [InlineData("""{ "runAsRoot": false, "capabilities": ["NET_ADMIN", "SETUID"] }""", "SETUID")]
    [InlineData("""{ "privileged": true, "capabilities": ["SETGID"] }""", "SETGID")]
    public void A_workload_that_does_not_start_as_root_is_refused_a_user_switching_capability(string privileges, string capability)
    {
        DeploymentManifestParser.Parse(Manifest(privileges), NoValidators, out var errors);

        var error = errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DeploymentValidationCodes.CapabilityRequiresRunAsRoot);
        error.Path.Should().Be("deployment.workloads[0].privileges.capabilities");
        error.Message.Should().Contain(capability).And.Contain("runAsRoot");
    }

    [Fact]
    public void Both_user_switching_capabilities_without_root_are_each_reported()
    {
        DeploymentManifestParser.Parse(Manifest("""{ "capabilities": ["SETUID", "SETGID"] }"""), NoValidators, out var errors);

        errors.Should().HaveCount(2);
        errors.Should().OnlyContain(e => e.Code == DeploymentValidationCodes.CapabilityRequiresRunAsRoot);
        errors.Select(e => e.Message).Should().Contain(m => m.Contains("'SETUID'")).And.Contain(m => m.Contains("'SETGID'"));
    }

    [Fact]
    public void A_non_root_workload_keeps_the_other_capabilities()
    {
        DeploymentManifestParser.Parse(Manifest("""{ "capabilities": ["NET_ADMIN", "NET_BIND_SERVICE"] }"""), NoValidators, out var errors);

        errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("setuid")]
    [InlineData("SetGid")]
    [InlineData("CAP_SETUID")]
    [InlineData("SET_UID")]
    public void Capability_names_are_matched_exactly_as_Docker_and_Kubernetes_spell_them(string name)
    {
        DeploymentManifestParser.Parse(
            Manifest($$"""{ "runAsRoot": true, "capabilities": ["{{name}}"] }"""), NoValidators, out var errors);

        var error = errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DeploymentValidationCodes.UnknownEnumValue);
        error.Path.Should().Be("deployment.workloads[0].privileges.capabilities[0]");
        error.Message.Should().Contain("SETUID, SETGID");
    }

    [Fact]
    public void A_duplicate_user_switching_capability_is_refused()
    {
        DeploymentManifestParser.Parse(
            Manifest("""{ "runAsRoot": true, "capabilities": ["SETUID", "SETUID"] }"""), NoValidators, out var errors);

        errors.Should().ContainSingle().Which.Code.Should().Be(DeploymentValidationCodes.DuplicateCapability);
    }

    [Fact]
    public void A_wrongly_typed_runAsRoot_is_reported_once_and_not_again_as_a_missing_runAsRoot()
    {
        DeploymentManifestParser.Parse(
            Manifest("""{ "runAsRoot": "true", "capabilities": ["SETUID"] }"""), NoValidators, out var errors);

        var error = errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DeploymentValidationCodes.WrongType);
        error.Path.Should().Be("deployment.workloads[0].privileges.runAsRoot");
    }

    public static TheoryData<WorkloadCapability> EveryCapability() => new(Enum.GetValues<WorkloadCapability>());

    [Theory]
    [MemberData(nameof(EveryCapability))]
    public void Every_capability_keeps_its_manifest_name_in_the_consent_profile(WorkloadCapability capability)
    {
        var name = JsonSerializer.Serialize(capability).Trim('"');

        var parsed = DeploymentManifestParser.Parse(
            Manifest($$"""{ "runAsRoot": true, "capabilities": ["{{name}}"] }"""), NoValidators, out var errors);

        errors.Should().BeEmpty();
        var workload = parsed!.Workloads.Single();
        workload.Privileges!.Capabilities.Should().Equal(capability);
        WorkloadPrivilegeRequirements.FromWorkload(workload, new Dictionary<string, string>())
            .Capabilities.Should().BeEquivalentTo(new[] { name });
    }
}
