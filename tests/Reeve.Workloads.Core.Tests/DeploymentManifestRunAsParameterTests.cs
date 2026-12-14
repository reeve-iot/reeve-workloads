using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests;

public sealed class DeploymentManifestRunAsParameterTests
{
    private static readonly IReadOnlyList<IWorkloadExtensionValidator> NoValidators = [];

    private static JsonElement Manifest(string privilegesJson, string parametersJson)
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
              "parameters": {{parametersJson}},
              "health": { "mode": "container" },
              "extensions": { "reeve": { "protocol": { "version": "1", "minSupported": "1" } } }
            }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("security.runAsUser", "1000")]
    [InlineData("security.runAsGroup", "1000")]
    [InlineData("security.fsGroup", "1000")]
    public void A_manifest_may_require_a_run_as_id_and_suggest_its_default(string name, string suggestion)
    {
        var parsed = DeploymentManifestParser.Parse(
            Manifest("{}", $$"""[{ "name": "{{name}}", "type": "integer", "required": true, "default": {{suggestion}} }]"""),
            NoValidators, out var errors);

        errors.Should().BeEmpty();
        var parameter = parsed!.Workloads.Single().Parameters.Single(p => p.Name == name);
        parameter.Required.Should().BeTrue();
        parameter.Default.Should().Be(suggestion);
    }

    [Fact]
    public void Required_stays_refused_on_a_reserved_name_the_operator_cannot_be_asked_for()
    {
        DeploymentManifestParser.Parse(
            Manifest("{}", """[{ "name": "security.userNamespace", "type": "boolean", "required": true }]"""),
            NoValidators, out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.ReservedParameterOverride
            && e.Message.Contains("security.userNamespace", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "runAsRoot": true }""", "security.runAsUser", "privileges.runAsRoot")]
    [InlineData("""{ "fsGroup": 1000 }""", "security.fsGroup", "privileges.fsGroup")]
    public void A_manifest_that_suggests_a_value_twice_is_refused_and_told_which_two(
        string privileges, string name, string other)
    {
        DeploymentManifestParser.Parse(
            Manifest(privileges, $$"""[{ "name": "{{name}}", "type": "integer", "default": 1000 }]"""),
            NoValidators, out var errors);

        errors.Should().ContainSingle(e => e.Code == DeploymentValidationCodes.ReservedParameterOverride)
            .Which.Message.Should().Contain(name).And.Contain(other);
    }
}
