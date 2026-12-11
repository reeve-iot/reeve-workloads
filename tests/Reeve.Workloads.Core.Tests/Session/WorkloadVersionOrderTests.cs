using AwesomeAssertions;
using Reeve.Workloads.Core.Session;
using Xunit;

namespace Reeve.Workloads.Core.Tests.Session;

public sealed class WorkloadVersionOrderTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.4", true)]
    [InlineData("1.2.4", "1.2.3", false)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("v1.2.3", "1.2.4", true)]
    [InlineData("1.2.3-rc1", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.3-rc1", false)]
    [InlineData("1.2.3+build9", "1.2.4", true)]
    [InlineData("abc", "1.2.3", true)]
    [InlineData("1.2.3", "abc", false)]
    [InlineData("abc", "abd", true)]
    [InlineData(null, "1.2.3", false)]
    [InlineData("1.2.3", null, false)]
    [InlineData("  ", "1.2.3", false)]
    [InlineData("V1.2.3", "1.2.4", true)]
    [InlineData("1.2", "1.2.1", true)]
    [InlineData("1", "1.0.1", true)]
    [InlineData("1.2.3", "1.2", false)]
    [InlineData("1.2.3-alpha", "1.2.3-beta", true)]
    [InlineData("1.2.3-beta", "1.2.3-alpha", false)]
    [InlineData("1.2.3-rc1+build9", "1.2.3", true)]
    [InlineData("1.2.3-", "1.2.3", false)]
    [InlineData("1.2.3+build9", "1.2.3", false)]
    [InlineData("1.2.3.4", "1.2.4", true)]
    [InlineData("1.x.3", "1.2.3", true)]
    [InlineData("1.2.x", "1.2.3", true)]
    [InlineData("-1.2.3", "1.2.3", true)]
    [InlineData("1.-2.3", "1.2.3", true)]
    [InlineData("1.2.-3", "1.2.3", true)]
    [InlineData("v", "1.2.3", true)]
    [InlineData("1.9.0", "1.10.0", true)]
    public void Older_means_what_the_hosts_loader_meant_by_it(
        string? running, string? installed, bool expectedOlder)
        => WorkloadVersionOrder.IsOlder(running, installed).Should().Be(expectedOlder);

    [Theory]
    [InlineData("1.2.3", "1.2.3", 0)]
    [InlineData("v1.2.3", "1.2.3+meta", 0)]
    [InlineData("1.2.3", "1.2.3-rc1", 1)]
    [InlineData("1.2.3-rc1", "1.2.3", -1)]
    [InlineData("1.2.3", "garbage", 1)]
    [InlineData("garbage", "1.2.3", -1)]
    [InlineData("abc", "abc", 0)]
    [InlineData(null, null, 0)]
    public void Compare_orders_parseable_versions_before_unparseable_ones(string? left, string? right, int expectedSign)
        => Math.Sign(WorkloadVersionOrder.Compare(left, right)).Should().Be(expectedSign);
}
