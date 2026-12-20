using System.Text.Json;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain;
using Reeve.Workloads.Manifest;

namespace Reeve.Workloads.Core.Tests;

public sealed class DeploymentManifestScratchTests
{
    private static readonly IReadOnlyList<IWorkloadExtensionValidator> NoValidators = [];

    private static DeploymentManifest? Parse(string scratchJson, out IReadOnlyList<DeploymentValidationError> errors)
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
              "volumes": [ { "id": "data", "mountPath": "/data", "size": "1Gi", "criticality": "cache" } ],
              "configMapMount": [ { "mountPath": "/etc/app", "parameter": "appConfig" } ],
              "parameters": [ { "name": "appConfig", "type": "text" } ],
              "scratch": {{scratchJson}},
              "health": { "mode": "container" },
              "extensions": { "reeve": { "protocol": { "version": "1", "minSupported": "1" } } }
            }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var parsed = DeploymentManifestParser.Parse(doc.RootElement.Clone(), NoValidators, out var errs);
        errors = errs;
        return parsed;
    }

    [Fact]
    public void Scratch_directories_are_read_in_order()
    {
        var parsed = Parse("""[{ "mountPath": "/tmp", "size": "64Mi" }, { "mountPath": "/run/app", "size": "1Mi" }]""", out var errors);

        errors.Should().BeEmpty();
        parsed!.Workloads.Single().Scratch.Select(s => (s.MountPath, s.Size))
            .Should().Equal(("/tmp", "64Mi"), ("/run/app", "1Mi"));
    }

    [Theory]
    [InlineData("""[{ "mountPath": "tmp", "size": "64Mi" }]""", DeploymentValidationCodes.InvalidMountPath)]
    [InlineData("""[{ "mountPath": "/tmp/../etc", "size": "64Mi" }]""", DeploymentValidationCodes.InvalidMountPath)]
    [InlineData("""[{ "mountPath": "/data", "size": "64Mi" }]""", DeploymentValidationCodes.DuplicateMountPath)]
    [InlineData("""[{ "mountPath": "/etc/app", "size": "64Mi" }]""", DeploymentValidationCodes.DuplicateMountPath)]
    [InlineData("""[{ "mountPath": "/tmp", "size": "1Mi" }, { "mountPath": "/tmp", "size": "1Mi" }]""", DeploymentValidationCodes.DuplicateMountPath)]
    [InlineData("""[{ "mountPath": "/tmp", "size": "0" }]""", DeploymentValidationCodes.InvalidQuantity)]
    [InlineData("""[{ "mountPath": "/tmp", "size": "lots" }]""", DeploymentValidationCodes.InvalidQuantity)]
    public void A_scratch_directory_the_runtime_could_not_mount_bounded_is_refused(string scratch, string code)
    {
        Parse(scratch, out var errors);

        errors.Should().ContainSingle().Which.Code.Should().Be(code);
    }

    [Fact]
    public void A_scratch_directory_without_a_size_is_refused()
    {
        Parse("""[{ "mountPath": "/tmp" }]""", out var errors);

        errors.Should().ContainSingle().Which.Path.Should().EndWith("scratch[0].size");
    }

    [Fact]
    public void A_scratch_directory_is_memory_backed_unless_it_asks_for_disk()
    {
        var parsed = Parse("""[{ "mountPath": "/tmp", "size": "64Mi" }, { "mountPath": "/c", "size": "1Gi", "medium": "disk" }, { "mountPath": "/m", "size": "1Mi", "medium": "memory" }]""", out var errors);

        errors.Should().BeEmpty();
        parsed!.Workloads.Single().Scratch.Select(s => s.Medium)
            .Should().Equal(ScratchMedium.Memory, ScratchMedium.Disk, ScratchMedium.Memory);
    }

    [Theory]
    [InlineData("""[{ "mountPath": "/tmp", "size": "64Mi", "medium": "ssd" }]""", DeploymentValidationCodes.UnknownEnumValue)]
    [InlineData("""[{ "mountPath": "/tmp", "size": "64Mi", "medium": 1 }]""", DeploymentValidationCodes.WrongType)]
    public void A_scratch_medium_that_is_not_memory_or_disk_is_refused(string scratch, string code)
    {
        Parse(scratch, out var errors);

        errors.Should().ContainSingle().Which.Code.Should().Be(code);
    }
}
