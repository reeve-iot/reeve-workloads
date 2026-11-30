using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Domain.Entities.Documents;
using Xunit;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class NodeLocalStatePathCanonicalizationTests
{
    [Theory]
    [InlineData("/var/lib/reeve/workloads/com.acme.zigbee/zigbee/state", "/var/lib/reeve/workloads/com.acme.zigbee/zigbee")]
    [InlineData("/var/lib/reeve/workloads/com.acme.zigbee/zigbee/state/x", "/var/lib/reeve/workloads/com.acme.zigbee/zigbee")]
    [InlineData("/var/lib/reeve/workloads/com.acme.zigbee/zigbee", "/var/lib/reeve/workloads/com.acme.zigbee/zigbee")]
    [InlineData("/var/lib/reeve/workloads/com.acme.zigbee/zigbee2", "/var/lib/reeve/workloads/com.acme.zigbee/zigbee2")]
    public void A_stored_node_local_state_path_is_cut_back_to_the_per_workload_directory(string stored, string expected) =>
        WorkloadDocumentMapper.CanonicalNodeLocalStatePath(stored, "com.acme.zigbee", "zigbee").Should().Be(expected);
}
