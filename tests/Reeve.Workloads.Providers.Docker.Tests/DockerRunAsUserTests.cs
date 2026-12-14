using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Docker.DotNet;
using Docker.DotNet.Models;
using NSubstitute;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerRunAsUserTests
{
    private const string Image = "ghcr.io/reeve/matter@sha256:1111111111111111111111111111111111111111111111111111111111111111";

    private static WorkloadDesiredSpec Spec(ResolvedPrivileges? privileges) => new()
    {
        GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        GroupId = "com.reeve.matter",
        WorkloadId = "matter",
        InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        Inst8 = "11111111",
        Provider = DockerProvider.Id,
        ResourceName = "reeve-wl-com-reeve-matter-matter-11111111",
        SecretName = "reeve-wl-com-reeve-matter-matter-11111111",
        Labels = new Dictionary<string, string>(),
        Image = Image,
        Kind = WorkloadKind.SingleNode,
        Privileges = privileges,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "abc123def456",
    };

    private static CreateContainerParameters Build(ResolvedPrivileges? privileges)
    {
        var spec = Spec(privileges);
        return new DockerContainerManager().BuildContainerParameters(new DockerContainerRenderContext
        {
            Spec = spec,
            ContainerName = "c",
            SharedNetworkName = "reeve",
            Privilege = new DockerPrivilegeRenderer().RenderPrivileges(spec),
            Resource = new DockerResourceRenderer().RenderResources(spec),
            NetworkHostConfig = new HostConfig(),
        });
    }

    public static TheoryData<ResolvedPrivileges?> AnyPrivileges() => new()
    {
        null!,
        new ResolvedPrivileges(),
        new ResolvedPrivileges { RunAsUser = 0 },
        new ResolvedPrivileges { RunAsUser = 0, Privileged = true, Capabilities = ["NET_ADMIN"] },
    };

    [Theory]
    [MemberData(nameof(AnyPrivileges))]
    public void Every_container_is_created_with_no_new_privileges(ResolvedPrivileges? privileges)
    {
        new DockerPrivilegeRenderer().RenderPrivileges(Spec(privileges)).HostConfig.SecurityOpt
            .Should().Equal("no-new-privileges");
        Build(privileges).HostConfig!.SecurityOpt!.Should().Equal("no-new-privileges");
    }

    private static IDockerClient Daemon(List<CreateContainerParameters> created)
    {
        var client = Substitute.For<IDockerClient>();
        client.Containers.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                created.Add(call.Arg<CreateContainerParameters>());
                return Task.FromResult(new CreateContainerResponse { ID = "c-1" });
            });
        return client;
    }

    public static TheoryData<ResolvedPrivileges?, string?> OperatorUsers() => new()
    {
        { null, null },
        { new ResolvedPrivileges(), null },
        { new ResolvedPrivileges { RunAsUser = 2000 }, "2000" },
        { new ResolvedPrivileges { RunAsUser = 2000, RunAsGroup = 3000 }, "2000:3000" },
        { new ResolvedPrivileges { RunAsUser = 0 }, "0" },
    };

    [Theory]
    [MemberData(nameof(OperatorUsers))]
    public async Task A_container_runs_as_the_operators_user_or_else_as_its_images_without_reading_the_image(
        ResolvedPrivileges? privileges, string? expected)
    {
        var created = new List<CreateContainerParameters>();
        var client = Daemon(created);

        var result = await new DockerContainerManager().CreateAndStartAsync(client, Build(privileges), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var user = created.Should().ContainSingle().Which.User;
        if (expected is null)
            user.Should().BeNullOrEmpty();
        else
            user.Should().Be(expected);
        await client.Images.DidNotReceive().InspectImageAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
