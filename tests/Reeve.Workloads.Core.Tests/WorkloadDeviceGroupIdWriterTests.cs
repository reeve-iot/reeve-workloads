using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.DeploymentFixtures;

namespace Reeve.Workloads.Core.Tests;

public sealed class WorkloadDeviceGroupIdWriterTests
{
    private readonly FakeDeviceGroupSource groups = new();

    [Fact]
    public async Task A_manifest_without_privileges_keeps_the_operator_values_as_they_are()
    {
        var operatorValues = new Dictionary<string, string?> { ["acc"] = "/dev/a", ["acc:gid"] = "7" };

        var result = await Writer().ApplyAsync(
            DeploymentManifestBuilder.Workload(), operatorValues, operatorValues, CancellationToken.None);

        result.Should().BeEquivalentTo(operatorValues);
    }

    [Fact]
    public async Task A_device_slot_without_a_parameter_is_left_alone()
    {
        var manifest = DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges { Devices = [new WorkloadDevice { Parameter = string.Empty }] });
        var operatorValues = new Dictionary<string, string?> { [":gid"] = "7" };

        var result = await Writer().ApplyAsync(manifest, operatorValues, new Dictionary<string, string?>(), CancellationToken.None);

        result.Should().BeEquivalentTo(operatorValues);
    }

    [Fact]
    public async Task An_auto_slot_gets_the_group_id_its_bound_path_resolves_to()
    {
        groups.With("/dev/a", 44);

        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", " /dev/a "));

        result["acc:gid"].Should().Be("44");
    }

    [Fact]
    public async Task A_client_supplied_group_id_is_cleared_when_the_slot_is_not_auto()
    {
        groups.With("/dev/a", 44);

        var result = await ApplyAsync(WorkloadDeviceGroup.None, maxCount: 1, ("acc", "/dev/a"), ("acc:gid", "999"));

        result.Should().NotContainKey("acc:gid");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_stale_group_id_is_cleared_when_the_slot_has_no_bound_path(string? path)
    {
        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", path), ("acc:gid", "999"));

        result.Should().NotContainKey("acc:gid");
    }

    [Fact]
    public async Task A_path_the_inventory_has_not_seen_gets_no_group_id()
    {
        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", "/dev/unseen"), ("acc:gid", "999"));

        result.Should().NotContainKey("acc:gid");
    }

    [Fact]
    public async Task Sightings_that_agree_give_the_group_id()
    {
        groups.With("/dev/a", 44);
        groups.With("/dev/a", 44);

        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", "/dev/a"));

        result["acc:gid"].Should().Be("44");
    }

    [Fact]
    public async Task Sightings_that_disagree_give_no_group_id()
    {
        groups.With("/dev/a", 44);
        groups.With("/dev/a", 45);

        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", "/dev/a"), ("acc:gid", "999"));

        result.Should().NotContainKey("acc:gid");
    }

    [Fact]
    public async Task A_sighting_without_a_group_gives_no_group_id()
    {
        groups.With("/dev/a", 44);
        groups.With("/dev/a", null);

        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", "/dev/a"));

        result.Should().NotContainKey("acc:gid");
    }

    [Fact]
    public async Task A_multi_slot_device_is_rewritten_per_indexed_key()
    {
        groups.With("/dev/a", 44);
        groups.With("/dev/b", 55);

        var result = await ApplyAsync(
            WorkloadDeviceGroup.Auto, maxCount: 3, ("acc[0]", "/dev/a"), ("acc[1]", "/dev/b"), ("acc[2]", "/dev/none"),
            ("acc[2]:gid", "999"));

        result["acc[0]:gid"].Should().Be("44");
        result["acc[1]:gid"].Should().Be("55");
        result.Should().NotContainKey("acc[2]:gid");
    }

    [Fact]
    public async Task Values_the_writer_does_not_own_are_carried_over()
    {
        groups.With("/dev/a", 44);

        var result = await ApplyAsync(WorkloadDeviceGroup.Auto, maxCount: 1, ("acc", "/dev/a"), ("logLevel", "debug"));

        result["logLevel"].Should().Be("debug");
        result["acc"].Should().Be("/dev/a");
    }

    private WorkloadDeviceGroupIdWriter Writer() => new(groups);

    private async Task<Dictionary<string, string?>> ApplyAsync(
        WorkloadDeviceGroup group, int maxCount, params (string Key, string? Value)[] values)
    {
        var manifest = DeploymentManifestBuilder.Workload(
            privileges: new WorkloadPrivileges
            {
                Devices = [new WorkloadDevice { Parameter = "acc", MaxCount = maxCount, Group = group }],
            });
        var operatorValues = values.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return await Writer().ApplyAsync(manifest, operatorValues, operatorValues, CancellationToken.None);
    }
}
