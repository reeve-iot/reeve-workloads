using System;
using System.Linq;
using AwesomeAssertions;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerLogAssembleTests
{
    [Fact]
    public void Timestamped_daemon_lines_carry_their_time_and_the_restart_marker_has_none()
    {
        var logs = DockerLogReader.Assemble(
            currentLog: "2026-11-21T10:15:31.000000100Z cur-1\n",
            previousLog: "2026-11-21T10:15:30.500000000Z prev-1\nunstamped\n",
            previousSpecHash: "abcdef0123456789",
            includePrevious: true,
            tailLines: 10);

        logs.Lines.Select(l => l.Text).Should().Equal(
            "prev-1", "unstamped", "--- previous container instance (spec-hash: abcdef012345) ---", "cur-1");
        logs.Lines.Select(l => l.AtUtc).Should().Equal(
            new DateTimeOffset(2026, 11, 21, 10, 15, 30, 500, TimeSpan.Zero),
            null,
            null,
            new DateTimeOffset(2026, 11, 21, 10, 15, 31, TimeSpan.Zero).AddTicks(1));
        logs.Lines[2].IsRestartMarker.Should().BeTrue();
    }

    [Fact]
    public void Without_a_previous_container_there_is_no_marker_and_the_tail_caps_the_current_log()
    {
        var logs = DockerLogReader.Assemble(
            currentLog: "cur-1\ncur-2\ncur-3",
            previousLog: null,
            previousSpecHash: null,
            includePrevious: false,
            tailLines: 2);

        logs.Lines.Should().OnlyContain(l => !l.IsRestartMarker);
        logs.Lines.Select(l => l.Text).Should().Equal("cur-2", "cur-3");
        logs.Truncated.Should().BeTrue();
    }

    [Fact]
    public void A_previous_container_that_printed_nothing_keeps_its_marker()
    {
        var logs = DockerLogReader.Assemble(
            currentLog: "cur-1",
            previousLog: string.Empty,
            previousSpecHash: "hash-prev",
            includePrevious: true,
            tailLines: 10);

        logs.Lines.Select(l => l.IsRestartMarker).Should().Equal(true, false);
        logs.Truncated.Should().BeFalse();
    }

    [Theory]
    [InlineData("prev-1\nprev-2", "cur-1\ncur-2", new[] { "prev-1", "prev-2", "cur-1", "cur-2" }, false)]
    [InlineData("prev-1\nprev-2\nprev-3", "cur-1", new[] { "prev-2", "prev-3", "cur-1" }, true)]
    [InlineData("prev-1", "cur-1\ncur-2\ncur-3", new[] { "prev-1", "cur-2", "cur-3" }, true)]
    public void The_tail_counts_for_each_log_separately(
        string previousLog, string currentLog, string[] kept, bool truncated)
    {
        var logs = DockerLogReader.Assemble(currentLog, previousLog, "hash-prev", includePrevious: true, tailLines: 2);

        logs.Lines.Where(l => !l.IsRestartMarker).Select(l => l.Text).Should().Equal(kept);
        logs.Lines.Should().ContainSingle(l => l.IsRestartMarker);
        logs.Truncated.Should().Be(truncated);
    }
}
