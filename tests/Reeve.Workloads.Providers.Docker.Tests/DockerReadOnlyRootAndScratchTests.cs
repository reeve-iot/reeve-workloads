using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Docker.DotNet.Models;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Providers.Docker;
using Xunit;

namespace Reeve.Workloads.Providers.Docker.Tests;

public sealed class DockerReadOnlyRootAndScratchTests
{
    private static WorkloadDesiredSpec Spec() => new()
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
        Image = "ghcr.io/reeve/matter@sha256:1111111111111111111111111111111111111111111111111111111111111111",
        Kind = WorkloadKind.SingleNode,
        Health = new WorkloadHealth { Mode = WorkloadHealthMode.Container },
        SpecHash = "abc123def456",
    };

    private static CreateContainerParameters Build(WorkloadDesiredSpec spec)
        => new DockerContainerManager().BuildContainerParameters(new DockerContainerRenderContext
        {
            Spec = spec,
            ContainerName = "c",
            SharedNetworkName = "reeve",
            Privilege = new DockerPrivilegeRenderer().RenderPrivileges(spec),
            Resource = new DockerResourceRenderer().RenderResources(spec),
            NetworkHostConfig = new HostConfig(),
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_root_filesystem_is_read_only_exactly_when_the_operator_set_it(bool readOnly)
        => Build(Spec() with { ReadOnlyRootFilesystem = readOnly }).HostConfig!.ReadonlyRootfs.Should().Be(readOnly);

    [Fact]
    public void Each_scratch_directory_is_a_tmpfs_bounded_by_its_size_beside_the_volumes()
    {
        var spec = Spec() with
        {
            Volumes =
            [
                new ResolvedVolume { Id = "data", MountPath = "/data", Size = "1Gi", Criticality = VolumeCriticality.Cache, ResourceName = "vol-data" },
            ],
            ScratchMounts =
            [
                new ResolvedScratchMount { MountPath = "/tmp", Size = "64Mi", SizeBytes = 67108864 },
                new ResolvedScratchMount { MountPath = "/run/app", Size = "1Mi", SizeBytes = 1048576 },
            ],
        };

        var mounts = Build(spec).HostConfig!.Mounts!;

        mounts.Select(m => (m.Type, m.Target, m.TmpfsOptions?.SizeBytes)).Should().Equal(
            ("volume", "/data", null),
            ("tmpfs", "/tmp", 67108864L),
            ("tmpfs", "/run/app", 1048576L));
    }

    [Fact]
    public void A_workload_without_volumes_or_scratch_mounts_nothing()
        => Build(Spec()).HostConfig!.Mounts.Should().BeNull();

    private static WorkloadDesiredSpec DiskScratchSpec() => Spec() with
    {
        ScratchMounts =
        [
            new ResolvedScratchMount { MountPath = "/var/cache/app", Size = "1Gi", SizeBytes = 1073741824, Medium = ScratchMedium.Disk },
        ],
    };

    [Fact]
    public void A_disk_scratch_directory_is_refused_at_the_mount_with_the_path_and_size_named()
    {
        var act = () => Build(DiskScratchSpec());

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain("/var/cache/app").And.Contain("1Gi").And.Contain("Kubernetes").And.Contain("publisher");
    }

    [Fact]
    public void A_disk_scratch_directory_is_refused_by_the_deployment_validator()
        => new DockerDeploymentValidator().Validate(DiskScratchSpec())
            .Should().ContainSingle(c => c.Id == DockerDeploymentValidator.DiskScratchRejectionId)
            .Which.Should().Match<Reeve.Workloads.Abstractions.Providers.PreflightCheck>(c => !c.Passed);

    [Fact]
    public void A_memory_scratch_directory_passes_the_deployment_validator()
        => new DockerDeploymentValidator().Validate(Spec() with
            {
                ScratchMounts = [new ResolvedScratchMount { MountPath = "/tmp", Size = "64Mi", SizeBytes = 67108864 }],
            })
            .Should().BeEmpty();
}
