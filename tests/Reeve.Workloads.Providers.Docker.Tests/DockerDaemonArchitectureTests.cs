using Docker.DotNet.Models;
using AwesomeAssertions;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerDaemonArchitectureTests
{
    [Fact]
    public void The_version_endpoint_decides_the_daemon_architecture_when_it_reports_one()
    {
        var arch = DockerDaemonGate.ResolveDaemonGoArch(
            new VersionResponse { Arch = "aarch64" },
            new SystemInfoResponse { Architecture = "x86_64" });

        arch.Should().Be("arm64");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void The_system_info_architecture_is_used_when_the_version_endpoint_reports_none(string? versionArch)
    {
        var arch = DockerDaemonGate.ResolveDaemonGoArch(
            new VersionResponse { Arch = versionArch! },
            new SystemInfoResponse { Architecture = " X86_64 " });

        arch.Should().Be("amd64");
    }

    [Fact]
    public void No_architecture_is_resolved_when_neither_endpoint_reports_one()
    {
        DockerDaemonGate.ResolveDaemonGoArch(null, new SystemInfoResponse { Architecture = " " }).Should().BeNull();
    }
}
