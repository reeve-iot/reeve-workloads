using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class SpecHasherEveryFieldTests
{
    private const string EveryFieldGoldenHash = "6ce3ad848868d78c842bbbdfecddd9796bf748b8f623a51f82ad037bde5dc7d9";

    private const string EveryFieldWithReferencesGoldenHash = "3df1c02b070cfa7d4daadc9bc67a1b41da0895d7be91b1086a656e7a378c7854";

    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void A_spec_that_sets_every_hashed_field_has_a_pinned_hash()
    {
        SpecHasher.Compute(EveryField()).Should().Be(EveryFieldGoldenHash);
    }

    [Fact]
    public void Parameter_references_are_hashed_by_name_in_ordinal_order()
    {
        var references = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["b"] = "ref-b",
            ["a"] = null,
        };

        SpecHasher.Compute(EveryField(), references).Should().Be(EveryFieldWithReferencesGoldenHash);
    }

    [Fact]
    public void An_empty_reference_map_hashes_like_no_references()
    {
        SpecHasher.Compute(EveryField(), new Dictionary<string, string?>()).Should().Be(EveryFieldGoldenHash);
    }

    [Fact]
    public void The_order_of_unordered_collections_does_not_move_the_hash()
    {
        var spec = EveryField();
        var shuffled = spec with
        {
            Platforms = [.. spec.Platforms.Reverse()],
            NodeSelector = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["zone"] = "a", ["arch"] = "arm64" },
            Volumes = [.. spec.Volumes.Reverse()],
            ConfigMapMounts = [.. spec.ConfigMapMounts.Reverse()],
            ScratchMounts = [.. spec.ScratchMounts.Reverse()],
            Env = [.. spec.Env.Reverse()],
            Network = spec.Network! with { Ports = [.. spec.Network!.Ports.Reverse()] },
            Privileges = spec.Privileges! with
            {
                Capabilities = [.. spec.Privileges!.Capabilities.Reverse()],
                DevicePaths = [.. spec.Privileges!.DevicePaths.Reverse()],
                DeviceGroupIds = [.. spec.Privileges!.DeviceGroupIds.Reverse()],
                HostPaths = [.. spec.Privileges!.HostPaths.Reverse()],
            },
        };

        SpecHasher.Compute(shuffled).Should().Be(EveryFieldGoldenHash);
    }

    [Fact]
    public void The_order_of_attachments_moves_the_hash()
    {
        var spec = EveryField();
        var reversed = spec with { Network = spec.Network! with { Attachments = [.. spec.Network!.Attachments.Reverse()] } };

        SpecHasher.Compute(reversed).Should().NotBe(EveryFieldGoldenHash);
    }

    [Fact]
    public void Every_optional_section_left_out_changes_the_hash()
    {
        var spec = EveryField();

        SpecHasher.Compute(spec with { Resources = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { Network = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { Privileges = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { Observability = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { UnsupportedPodPatch = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { AppArmorProfile = null }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { UserNamespace = false }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { ReadOnlyRootFilesystem = false }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { ScratchMounts = [] }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { ScratchMounts = [.. spec.ScratchMounts.Select(m => m with { Medium = ScratchMedium.Disk })] }).Should().NotBe(EveryFieldGoldenHash);
        SpecHasher.Compute(spec with { Health = spec.Health with { Http = null } }).Should().NotBe(EveryFieldGoldenHash);
    }

    [Theory]
    [InlineData("SECRET")]
    [InlineData("LITERAL")]
    [InlineData("NULL_LITERAL")]
    [InlineData("HASH")]
    public void Changing_an_env_of_each_kind_moves_the_hash(string name)
    {
        var spec = EveryField();
        var changed = spec with
        {
            Env = [.. spec.Env.Select(e => e.Name == name ? Altered(e) : e)],
        };

        SpecHasher.Compute(changed).Should().NotBe(EveryFieldGoldenHash);
    }

    [Fact]
    public void Dropping_an_env_of_each_kind_moves_the_hash()
    {
        var spec = EveryField();

        foreach (var name in new[] { "SECRET", "LITERAL", "NULL_LITERAL", "HASH" })
        {
            var dropped = spec with { Env = [.. spec.Env.Where(e => e.Name != name)] };
            SpecHasher.Compute(dropped).Should().NotBe(EveryFieldGoldenHash, name);
        }
    }

    [Fact]
    public void The_app_version_env_and_flagged_envs_are_left_out_of_the_hash()
    {
        var spec = EveryField();
        var withoutExcluded = spec with
        {
            Env = [.. spec.Env.Where(e => e.Name is not "REEVE_APP_VERSION" and not "FLAGGED")],
        };
        var changedExcluded = spec with
        {
            Env = [.. spec.Env.Select(e => e.Name is "REEVE_APP_VERSION" or "FLAGGED" ? e with { Value = "other" } : e)],
        };

        SpecHasher.Compute(withoutExcluded).Should().Be(EveryFieldGoldenHash);
        SpecHasher.Compute(changedExcluded).Should().Be(EveryFieldGoldenHash);
    }

    private static ResolvedEnvVar Altered(ResolvedEnvVar env) => env.Kind switch
    {
        ResolvedEnvKind.SecretRef => env with { SecretRef = "another-secret" },
        ResolvedEnvKind.Literal => env with { Value = (env.Value ?? string.Empty) + "-changed" },
        _ => env with { Kind = ResolvedEnvKind.Literal, Value = "now-a-literal" },
    };

    private static WorkloadDesiredSpec EveryField() => new()
    {
        GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        GroupId = "com.reeve.every",
        WorkloadId = "w",
        InstanceId = InstanceId,
        Inst8 = WorkloadInstance.ComputeInst8(InstanceId),
        Provider = StandInProviders.KubernetesId,
        ResourceName = "reeve-wl-every-w-inst",
        SecretName = "reeve-wl-every-w-inst",
        Labels = new Dictionary<string, string>(),
        Image = "ghcr.io/x@sha256:1111111111111111111111111111111111111111111111111111111111111111",
        Platforms = ["linux/arm64", "linux/amd64"],
        Kind = WorkloadKind.PerNode,
        NodeSelector = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["arch"] = "arm64", ["zone"] = "a" },
        Resources = new ResolvedResources
        {
            RequestsCpu = "100m",
            RequestsMemory = null,
            LimitsCpu = null,
            LimitsMemory = "512Mi",
        },
        Network = new ResolvedNetwork
        {
            HostNetwork = false,
            Mode = WorkloadNetworkMode.OperatorNetwork,
            Attachments = ["vlan10", "vlan20"],
            Mdns = true,
            Ipv6Required = true,
            Ports =
            [
                new ResolvedPort { Name = "api", Port = 8080, Protocol = "TCP", HostPort = 18080 },
                new ResolvedPort { Name = "metrics", Port = 9090, Protocol = "TCP" },
            ],
        },
        Privileges = new ResolvedPrivileges
        {
            Capabilities = ["NET_RAW", "NET_ADMIN"],
            Privileged = false,
            DevicePassthroughPrivileged = true,
            RunAsUser = 0,
            RunAsGroup = 3000,
            FsGroup = 1000,
            TunDevice = true,
            DbusHostPath = "/run/dbus/system_bus_socket",
            DevicePaths = ["/dev/ttyUSB1", "/dev/ttyUSB0"],
            DeviceGroupIds = [20, 5],
            HostPaths =
            [
                new ResolvedHostPath { HostPath = "/sys/class", MountPath = "/host/sys" },
                new ResolvedHostPath { HostPath = "/proc/net", MountPath = "/host/net" },
            ],
            NodeLocalState = new ResolvedNodeLocalState { HostPath = "/var/lib/reeve/state", Criticality = VolumeCriticality.Recoverable },
        },
        UserNamespace = true,
        AppArmorProfile = "reeve-profile",
        ReadOnlyRootFilesystem = true,
        Volumes =
        [
            new ResolvedVolume { Id = "b", MountPath = "/b", Size = "2Gi", Criticality = VolumeCriticality.Critical, ResourceName = "pvc-b" },
            new ResolvedVolume { Id = "a", MountPath = "/a", Size = "1Gi", Criticality = VolumeCriticality.Cache, ResourceName = "pvc-a", AccessMode = "rwx" },
        ],
        ConfigMapMounts =
        [
            new ResolvedConfigMapMount { MountPath = "/etc/z", ConfigMapName = "cm-z" },
            new ResolvedConfigMapMount { MountPath = "/etc/a", ConfigMapName = "cm-a" },
        ],
        ScratchMounts =
        [
            new ResolvedScratchMount { MountPath = "/tmp", Size = "64Mi", SizeBytes = 64L * 1024 * 1024 },
            new ResolvedScratchMount { MountPath = "/run/app", Size = "1Mi", SizeBytes = 1024 * 1024 },
        ],
        Health = new WorkloadHealth
        {
            Mode = WorkloadHealthMode.Container,
            HeartbeatSeconds = 45,
            Http = new WorkloadHttpProbe { Port = 8080, LivenessPath = "/live", ReadinessPath = null },
        },
        Observability = new WorkloadObservability { Metrics = new WorkloadMetrics { Port = 9090, Path = "/metrics" } },
        Env =
        [
            new ResolvedEnvVar { Name = "SECRET", Kind = ResolvedEnvKind.SecretRef, SecretRef = "the-secret" },
            new ResolvedEnvVar { Name = "LITERAL", Kind = ResolvedEnvKind.Literal, Value = "v" },
            new ResolvedEnvVar { Name = "NULL_LITERAL", Kind = ResolvedEnvKind.Literal, Value = null },
            new ResolvedEnvVar { Name = "HASH", Kind = ResolvedEnvKind.SpecHash },
            new ResolvedEnvVar { Name = "REEVE_APP_VERSION", Kind = ResolvedEnvKind.Literal, Value = "1.2.3" },
            new ResolvedEnvVar { Name = "FLAGGED", Kind = ResolvedEnvKind.Literal, Value = "x", ExcludedFromSpecHash = true },
        ],
        UnsupportedPodPatch = new UnsupportedPodPatchSpec { PatchJson = """{"spec":{"b":1,"a":[2,1]}}""" },
        SpecHash = string.Empty,
    };
}
