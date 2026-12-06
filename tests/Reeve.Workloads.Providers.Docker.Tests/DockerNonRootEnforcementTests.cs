using System;
using System.Collections.Generic;
using System.Net;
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

public sealed class DockerNonRootEnforcementTests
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
        new ResolvedPrivileges { RunAsRoot = true },
        new ResolvedPrivileges { RunAsRoot = true, Privileged = true, Capabilities = ["NET_ADMIN"] },
    };

    [Theory]
    [MemberData(nameof(AnyPrivileges))]
    public void Every_container_is_created_with_no_new_privileges(ResolvedPrivileges? privileges)
    {
        new DockerPrivilegeRenderer().RenderPrivileges(Spec(privileges)).HostConfig.SecurityOpt
            .Should().Equal("no-new-privileges");
        Build(privileges).HostConfig!.SecurityOpt!.Should().Equal("no-new-privileges");
    }

    [Theory]
    [InlineData(null, "65532:65532")]
    [InlineData("", "65532:65532")]
    [InlineData("0", "65532:65532")]
    [InlineData("0:0", "65532:65532")]
    [InlineData("root", "65532:65532")]
    [InlineData("root:wheel", "65532:65532")]
    [InlineData("1000", "1000")]
    [InlineData("1000:1000", "1000:1000")]
    [InlineData("65532:0", "65532:0")]
    [InlineData("node", null)]
    [InlineData("toor:root", null)]
    [InlineData("+0", null)]
    [InlineData("-1", null)]
    public void The_image_user_is_kept_only_when_it_is_a_numeric_non_root_uid(string? imageUser, string? expected) =>
        DockerImageUserPolicy.Decide(imageUser).User.Should().Be(expected);

    private static IDockerClient Daemon(string? imageUser, List<CreateContainerParameters> created)
    {
        var client = Substitute.For<IDockerClient>();
        client.Images.InspectImageAsync(Image, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ImageInspectResponse { Config = new() { User = imageUser } }));
        client.Containers.CreateContainerAsync(Arg.Any<CreateContainerParameters>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                created.Add(call.Arg<CreateContainerParameters>());
                return Task.FromResult(new CreateContainerResponse { ID = "c-1" });
            });
        return client;
    }

    [Theory]
    [InlineData(null, "65532:65532")]
    [InlineData("root", "65532:65532")]
    [InlineData("1000:1000", "1000:1000")]
    public async Task A_container_without_consent_to_run_as_root_is_created_with_a_non_root_user(string? imageUser, string expected)
    {
        var created = new List<CreateContainerParameters>();
        var client = Daemon(imageUser, created);
        var parameters = Build(new ResolvedPrivileges { RunAsRoot = false });
        parameters.User.Should().BeNullOrEmpty("the user is decided from the image at create time");

        var result = await new DockerContainerManager().CreateAndStartAsync(client, parameters, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        created.Should().ContainSingle().Which.User.Should().Be(expected);
    }

    [Fact]
    public async Task A_named_image_user_is_refused_because_it_cannot_be_verified_as_non_root()
    {
        var created = new List<CreateContainerParameters>();
        var client = Daemon("toor", created);

        var result = await new DockerContainerManager().CreateAndStartAsync(client, Build(null), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("toor").And.Contain("runAsRoot");
        created.Should().BeEmpty("nothing is created for an image whose user may be root");
    }

    [Fact]
    public async Task An_unreadable_image_user_fails_the_create_closed()
    {
        var created = new List<CreateContainerParameters>();
        var client = Daemon(null, created);
        client.Images.InspectImageAsync(Image, Arg.Any<CancellationToken>())
            .Returns<Task<ImageInspectResponse>>(_ => throw new DockerApiException(HttpStatusCode.NotFound, "no such image"));

        var result = await new DockerContainerManager().CreateAndStartAsync(client, Build(null), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        created.Should().BeEmpty();
    }

    [Fact]
    public async Task Consent_to_run_as_root_creates_as_root_without_reading_the_image()
    {
        var created = new List<CreateContainerParameters>();
        var client = Daemon("1000", created);

        var result = await new DockerContainerManager()
            .CreateAndStartAsync(client, Build(new ResolvedPrivileges { RunAsRoot = true }), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        created.Should().ContainSingle().Which.User.Should().Be("0");
        await client.Images.DidNotReceive().InspectImageAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}
