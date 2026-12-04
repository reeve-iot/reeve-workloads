using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests;

public sealed class DeploymentManifestHostDbusTests
{
    private static readonly IReadOnlyList<IWorkloadExtensionValidator> NoValidators = [];

    private static JsonElement Manifest(string privilegesJson, string hostRequirementsJson, string parametersJson = "[]")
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
              "hostRequirements": {{hostRequirementsJson}},
              "parameters": {{parametersJson}},
              "extensions": { "reeve": { "protocol": { "version": "1", "minSupported": "1" } } }
            }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void A_hostDbus_workload_that_names_the_bus_name_it_calls_is_accepted()
    {
        var parsed = DeploymentManifestParser.Parse(
            Manifest("""{ "hostDbus": true }""", """[{ "kind": "dbus-service", "name": "org.bluez" }]"""),
            NoValidators, out var errors);

        errors.Should().BeEmpty();
        parsed!.Workloads.Single().HostRequirements.Should().ContainSingle().Which.Name.Should().Be("org.bluez");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[{ "kind": "multicast", "description": "mDNS" }]""")]
    public void A_hostDbus_workload_without_a_dbus_service_is_refused(string hostRequirements)
    {
        DeploymentManifestParser.Parse(Manifest("""{ "hostDbus": true }""", hostRequirements), NoValidators, out var errors);

        var error = errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DeploymentValidationCodes.HostDbusWithoutDbusService);
        error.Path.Should().Be("deployment.workloads[0].privileges.hostDbus");
    }

    [Theory]
    [InlineData("bluetoothd")]
    [InlineData(":1.42")]
    [InlineData("org.freedesktop.DBus")]
    [InlineData("org.bluez peer=(label=unconfined)")]
    public void A_hostDbus_workload_whose_dbus_service_is_not_a_callable_bus_name_is_refused(string name)
    {
        DeploymentManifestParser.Parse(
            Manifest("""{ "hostDbus": true }""", $$"""[{ "kind": "dbus-service", "name": {{JsonSerializer.Serialize(name)}} }]"""),
            NoValidators, out var errors);

        var error = errors.Should().ContainSingle().Subject;
        error.Code.Should().Be(DeploymentValidationCodes.InvalidDbusServiceName);
        error.Message.Should().Contain(name);
    }

    [Fact]
    public void Dbus_services_whose_profile_name_would_be_too_long_are_refused()
    {
        var names = Enumerable.Range(0, 6).Select(i => $"org.example.{new string((char)('a' + i), 40)}");
        var requirements = "[" + string.Join(",", names.Select(n => $$"""{ "kind": "dbus-service", "name": "{{n}}" }""")) + "]";

        DeploymentManifestParser.Parse(Manifest("""{ "hostDbus": true }""", requirements), NoValidators, out var errors);

        errors.Should().ContainSingle().Which.Code.Should().Be(DeploymentValidationCodes.InvalidDbusServiceName);
    }

    [Fact]
    public void A_dbus_service_of_a_workload_without_hostDbus_stays_a_description()
    {
        DeploymentManifestParser.Parse(
            Manifest("{}", """[{ "kind": "dbus-service", "name": "bluetoothd" }]"""),
            NoValidators, out var errors);

        errors.Should().BeEmpty();
    }

    [Fact]
    public void A_manifest_cannot_turn_the_hostDbus_AppArmor_profile_off_by_default()
    {
        var parameters = $$"""[{ "name": "{{WorkloadParameterResolver.HostDbusAppArmorParameterName}}", "type": "boolean", "default": "false" }]""";

        DeploymentManifestParser.Parse(
            Manifest("""{ "hostDbus": true }""", """[{ "kind": "dbus-service", "name": "org.bluez" }]""", parameters),
            NoValidators, out var errors);

        errors.Should().ContainSingle().Which.Code.Should().Be(DeploymentValidationCodes.ReservedParameterOverride);
    }
}
