using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests.Manifest;

public sealed class ExternalPortAndDeviceResourceManifestTests
{
    private static readonly IReadOnlyList<IWorkloadExtensionValidator> NoValidators = [];

    private static DeploymentManifest? Parse(string networkJson, string privilegesJson, string parametersJson, out IReadOnlyList<DeploymentValidationError> errors, string kind = "service")
    {
        using var doc = JsonDocument.Parse($$"""
            {
              "schemaVersion": 1,
              "workloads": [
                {
                  "id": "plane",
                  "displayName": "Plane",
                  "image": { "ref": "ghcr.io/reeve/media-plane", "digest": "sha256:{{new string('a', 64)}}", "platforms": ["linux/amd64"] },
                  "kind": "{{kind}}",
                  "health": { "mode": "container" },
                  "extensions": { "reeve": { "protocol": { "version": "1", "minSupported": "1" } } },
                  "network": {{networkJson}},
                  "privileges": {{privilegesJson}},
                  "parameters": {{parametersJson}}
                }
              ]
            }
            """);
        var manifest = DeploymentManifestParser.Parse(doc.RootElement.Clone(), NoValidators, out var found);
        errors = found;
        return manifest;
    }

    private const string Ports = """{ "ports": [ { "name": "media", "port": 8189, "protocol": "UDP", "external": true }, { "name": "control", "port": 9997, "protocol": "TCP" } ] }""";

    private const string GpuResource = """{ "deviceResources": [ { "parameter": "gpuResource", "description": "GPU" } ] }""";

    [Fact]
    public void A_port_marked_external_parses_and_the_others_stay_internal()
    {
        var manifest = Parse(Ports, "{}", "[]", out var errors);

        errors.Should().BeEmpty();
        manifest!.Workloads[0].Network!.Ports.Select(p => (p.Name, p.External)).Should().Equal(("media", true), ("control", false));
    }

    [Fact]
    public void An_external_port_on_a_scan_per_node_workload_is_refused()
    {
        Parse(Ports, "{}", "[]", out var errors, kind: "scan-per-node");

        errors.Should().ContainSingle(e => e.Code == DeploymentValidationCodes.InvalidPort)
            .Which.Path.Should().EndWith("network.ports[0].external");
    }

    [Fact]
    public void An_external_port_without_a_name_is_refused()
    {
        Parse("""{ "ports": [ { "port": 8189, "protocol": "UDP", "external": true } ] }""", "{}", "[]", out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.InvalidPort && e.Path.EndsWith("ports[0].external", StringComparison.Ordinal));
    }

    [Fact]
    public void An_external_flag_that_is_not_a_boolean_is_refused()
    {
        Parse("""{ "ports": [ { "name": "media", "port": 8189, "protocol": "UDP", "external": "yes" } ] }""", "{}", "[]", out var errors);

        errors.Should().Contain(e => e.Path.Contains("external", StringComparison.Ordinal));
    }

    [Fact]
    public void A_device_resource_slot_bound_to_a_text_parameter_parses()
    {
        var manifest = Parse(Ports, GpuResource, """[ { "name": "gpuResource", "type": "text" } ]""", out var errors);

        errors.Should().BeEmpty();
        manifest!.Workloads[0].Privileges!.DeviceResources.Should().ContainSingle()
            .Which.Should().Be(new WorkloadDeviceResource { Parameter = "gpuResource", Description = "GPU" });
    }

    [Fact]
    public void A_device_resource_slot_bound_to_a_non_text_parameter_is_refused()
    {
        Parse(Ports, GpuResource, """[ { "name": "gpuResource", "type": "devicePath" } ]""", out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.DeviceResourceParameterNotText);
    }

    [Fact]
    public void A_device_resource_slot_naming_an_undeclared_parameter_is_refused()
    {
        Parse(Ports, GpuResource, "[]", out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.UndeclaredParameterReference);
    }

    [Fact]
    public void Two_device_resource_slots_on_one_parameter_are_refused()
    {
        Parse(Ports, """{ "deviceResources": [ { "parameter": "gpuResource" }, { "parameter": "gpuResource" } ] }""",
            """[ { "name": "gpuResource", "type": "text" } ]""", out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.DuplicateDeviceResource);
    }

    [Fact]
    public void A_default_on_a_device_resource_parameter_is_refused_because_the_operator_names_the_device()
    {
        Parse(Ports, GpuResource, """[ { "name": "gpuResource", "type": "text", "default": "gpu.intel.com/i915" } ]""", out var errors);

        errors.Should().Contain(e => e.Code == DeploymentValidationCodes.DeviceResourceParameterDefault);
    }

    [Fact]
    public void An_unknown_key_on_a_device_resource_slot_is_refused()
    {
        Parse(Ports, """{ "deviceResources": [ { "parameter": "gpuResource", "count": 2 } ] }""",
            """[ { "name": "gpuResource", "type": "text" } ]""", out var errors);

        errors.Should().Contain(e => e.Path.Contains("count", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("network.externalService", "enum", "\"loadBalancer\"")]
    [InlineData("network.loadBalancerIP", "text", "\"192.0.2.10\"")]
    public void An_author_default_on_an_exposure_parameter_is_refused(string name, string type, string value)
    {
        var enumValues = type == "enum" ? """, "enumValues": ["none", "host", "nodePort", "loadBalancer"]""" : "";
        Parse(Ports, "{}", $$"""[ { "name": "{{name}}", "type": "{{type}}"{{enumValues}}, "default": {{value}} } ]""", out var errors);

        errors.Should().Contain(e => e.Message.Contains(name, StringComparison.Ordinal) && e.Message.Contains("operator", StringComparison.Ordinal));
    }
}
