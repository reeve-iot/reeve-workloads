using Reeve.Workloads.Domain;
using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;

using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Domain.DesiredSpec;
using Reeve.Workloads.Tests.Shared;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class SpecHasherGoldenTests
{
    private static readonly Guid InstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid GroupInstanceId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private const string MatterDigest = "sha256:" + "1111111111111111111111111111111111111111111111111111111111111111";
    private const string BleDigest = "sha256:" + "2222222222222222222222222222222222222222222222222222222222222222";

    private const string MatterGoldenHash = "0ab83d3bca63edee6530dc77c24397fe024a29420ac024547d20848b356bfcae";

    private const string BluetoothGoldenHash = "76ea9c6b597d90ed7914c1be363044541891f437474c4824e16db5c1a07d1b77";

    private const string ScanPerNodeGoldenHash = "3af966d07404db26f9b5dcc4cf689ff35c9d2a22df6d47735b82154fa5382f83";

    private const string MemoryScratchGoldenHash = "31a680ddbc024843571f90ca900f3f44b7462b7c34a91323de97fbc6f5a295c0";

    private const string SingleReplicaServiceGoldenHash = "2af73382cf6c961914c8d780d0f392d079b15bcef018743dd7961404cbe52ab5";

    private const string PerNodeReplicasGoldenHash = "74bf1620381fed43a0e0ed41b666619cd38cfa20a5ac08506aa0ef96c8c1975e";

    private const string ServiceReplicasBeforeSpreadGoldenHash = "339707f0a222a86dccd4d2a27df39b133352a253968f1582f730713b580f1fac";

    private const string SpreadServiceGoldenHash = "697ae69f79db46193887dd9b0b4a71003c8a8c32681ee54b66a168eac70a334a";

    [Fact]
    public void The_canonical_key_for_the_owning_plugin_type_is_frozen()
    {
        SpecHasher.GroupIdCanonicalKey.Should().Be("pluginTypeId");
    }

    [Fact]
    public void Matter_like_spec_hash_is_stable()
    {
        ComputeMatter().SpecHash.Should().Be(MatterGoldenHash);
    }

    [Fact]
    public void Bluetooth_like_spec_hash_is_stable()
    {
        ComputeBluetooth().SpecHash.Should().Be(BluetoothGoldenHash);
    }

    [Fact]
    public void The_two_golden_specs_hash_differently()
    {
        ComputeMatter().SpecHash.Should().NotBe(ComputeBluetooth().SpecHash);
    }

    [Fact]
    public void ScanPerNode_spec_hash_is_stable()
    {
        ComputeScanPerNode().SpecHash.Should().Be(ScanPerNodeGoldenHash);
    }

    [Fact]
    public void ScanPerNode_golden_differs_from_matter_and_bluetooth()
    {
        ComputeScanPerNode().SpecHash.Should().NotBe(ComputeMatter().SpecHash);
        ComputeScanPerNode().SpecHash.Should().NotBe(ComputeBluetooth().SpecHash);
    }

    [Fact]
    public void Empty_device_group_ids_hash_identically_to_the_field_being_absent()
    {
        var notSet = ComputeMatter();
        var explicitlyEmpty = notSet with { Privileges = notSet.Privileges! with { DeviceGroupIds = new List<int>() } };

        SpecHasher.Compute(notSet).Should().Be(MatterGoldenHash);
        SpecHasher.Compute(explicitlyEmpty).Should().Be(MatterGoldenHash);
    }

    [Fact]
    public void Granting_a_device_group_id_moves_the_hash()
    {
        var withoutGroup = ComputeMatter();
        var withGroup = withoutGroup with { Privileges = withoutGroup.Privileges! with { DeviceGroupIds = new[] { 5 } } };

        SpecHasher.Compute(withGroup).Should().NotBe(SpecHasher.Compute(withoutGroup));
    }

    [Fact]
    public void JoinsDeviceGroups_does_not_change_the_spec_hash()
    {
        var withoutFlag = ComputeMatter();
        var withFlag = withoutFlag with { Privileges = withoutFlag.Privileges! with { JoinsDeviceGroups = true } };

        SpecHasher.Compute(withFlag).Should().Be(MatterGoldenHash);
        SpecHasher.Compute(withFlag).Should().Be(SpecHasher.Compute(withoutFlag));
    }

    [Fact]
    public void An_env_flagged_out_of_the_hash_leaves_the_pinned_golden_unchanged()
    {
        var plain = ComputeMatter();
        var flagged = plain with
        {
            Env = [.. plain.Env, new ResolvedEnvVar { Name = "EXCLUDED", Kind = ResolvedEnvKind.Literal, Value = "v", ExcludedFromSpecHash = true }],
        };

        SpecHasher.Compute(flagged).Should().Be(MatterGoldenHash);
    }

    private static WorkloadDesiredSpec MatterWithMemoryScratch()
        => ComputeMatter() with
        {
            ReadOnlyRootFilesystem = true,
            ScratchMounts = [new ResolvedScratchMount { MountPath = "/tmp", Size = "64Mi", SizeBytes = 64L * 1024 * 1024 }],
        };

    [Fact]
    public void A_memory_scratch_mount_hashes_as_it_did_before_a_medium_existed()
    {
        SpecHasher.Compute(MatterWithMemoryScratch()).Should().Be(MemoryScratchGoldenHash);
    }

    [Fact]
    public void A_single_replica_service_hashes_as_it_did_before_the_replica_spread()
    {
        SpecHasher.Compute(ComputeMatter() with { Kind = WorkloadKind.Service }).Should().Be(SingleReplicaServiceGoldenHash);
    }

    [Fact]
    public void A_per_node_workload_hashes_as_it_did_before_the_replica_spread_whatever_its_replica_count()
    {
        SpecHasher.Compute(ComputeMatter() with { Kind = WorkloadKind.PerNode, Replicas = 3 }).Should().Be(PerNodeReplicasGoldenHash);
    }

    [Fact]
    public void A_service_with_several_replicas_hashes_with_the_replica_spread_baseline()
    {
        var spread = SpecHasher.Compute(ComputeMatter() with { Kind = WorkloadKind.Service, Replicas = 3 });

        spread.Should().Be(SpreadServiceGoldenHash).And.NotBe(ServiceReplicasBeforeSpreadGoldenHash);
    }

    private static WorkloadDesiredSpec ComputeMatter()
    {
        var wl = new WorkloadManifest
        {
            Id = "matter",
            DisplayName = "Matter",
            Image = new WorkloadImage
            {
                Ref = "ghcr.io/reeve/matter",
                Digest = MatterDigest,
                Platforms = new[] { "linux/amd64", "linux/arm64" },
            },
            Kind = WorkloadKind.SingleNode,
            Network = new WorkloadNetwork { Mdns = true },
            Privileges = new WorkloadPrivileges { Devices = new[] { new WorkloadDevice { Parameter = "serialPort" } } },
            Parameters = new[] { new WorkloadParameter { Name = "serialPort", Type = WorkloadParameterType.DevicePath } },
            Resources = new WorkloadResources
            {
                Requests = new ResourceQuantities { Cpu = "100m", Memory = "256Mi" },
                Limits = new ResourceQuantities { Memory = "512Mi" },
            },
            Health = new WorkloadHealth { Mode = new WorkloadHealthMode("adapter-session"), HeartbeatSeconds = 30 },
            Env = new[]
            {
                new WorkloadEnv { Name = "REEVE_GATEWAY_URL", From = "bootstrap:gatewayUrl" },
                new WorkloadEnv { Name = "REEVE_WORKLOAD_TOKEN", From = "bootstrap:workloadToken" },
            },
        };
        var resolved = WorkloadParameterResolver.Resolve(
            wl, new Dictionary<string, string?> { ["serialPort"] = "/dev/serial/by-id/usb-Thread" }, StandInProviders.Kubernetes);
        // the workload token is not part of the hash (spec-hash-excluded); it is resolved at render
        var settings = new WorkloadOrchestratorSettings();
        var bootstrap = new WorkloadBootstrapContext
        {
            InstanceId = InstanceId,
            SecretName = "reeve-wl-matter-token",
            Values = new Dictionary<string, BootstrapValue>(StringComparer.Ordinal)
            {
                ["gatewayUrl"] = BootstrapValue.Literal($"wss://reeve.local/ws/workloads/{InstanceId:D}"),
                ["workloadToken"] = BootstrapValue.HostCredential("workload-token"),
                ["specHash"] = BootstrapValue.SpecHash,
            },
        };
        return WorkloadDesiredSpecFactory.Compute(
            wl,
            settings,
            resolved,
            bootstrap,
            StandInProviders.Kubernetes,
            DefaultWorkloadResourceNamer.Instance,
            GroupInstanceId,
            "com.reeve.matter",
            InstanceId,
            "install-1");
    }

    private static WorkloadDesiredSpec ComputeScanPerNode()
    {
        var wl = new WorkloadManifest
        {
            Id = "matter",
            DisplayName = "Matter",
            Image = new WorkloadImage
            {
                Ref = "ghcr.io/reeve/matter",
                Digest = MatterDigest,
                Platforms = new[] { "linux/amd64", "linux/arm64" },
            },
            Kind = WorkloadKind.ScanPerNode,
            Network = new WorkloadNetwork { Mdns = true },
            Privileges = new WorkloadPrivileges { Devices = new[] { new WorkloadDevice { Parameter = "serialPort" } } },
            Parameters = new[] { new WorkloadParameter { Name = "serialPort", Type = WorkloadParameterType.DevicePath } },
            Resources = new WorkloadResources
            {
                Requests = new ResourceQuantities { Cpu = "100m", Memory = "256Mi" },
                Limits = new ResourceQuantities { Memory = "512Mi" },
            },
            Health = new WorkloadHealth { Mode = new WorkloadHealthMode("adapter-session"), HeartbeatSeconds = 30 },
            Env = new[]
            {
                new WorkloadEnv { Name = "REEVE_GATEWAY_URL", From = "bootstrap:gatewayUrl" },
                new WorkloadEnv { Name = "REEVE_WORKLOAD_TOKEN", From = "bootstrap:workloadToken" },
            },
        };
        var resolved = WorkloadParameterResolver.Resolve(
            wl, new Dictionary<string, string?> { ["serialPort"] = "/dev/serial/by-id/usb-Thread" }, StandInProviders.Kubernetes);
        // the workload token is not part of the hash (spec-hash-excluded); it is resolved at render
        var settings = new WorkloadOrchestratorSettings();
        var bootstrap = new WorkloadBootstrapContext
        {
            InstanceId = InstanceId,
            SecretName = "reeve-wl-matter-token",
            Values = new Dictionary<string, BootstrapValue>(StringComparer.Ordinal)
            {
                ["gatewayUrl"] = BootstrapValue.Literal($"wss://reeve.local/ws/workloads/{InstanceId:D}"),
                ["workloadToken"] = BootstrapValue.HostCredential("workload-token"),
                ["specHash"] = BootstrapValue.SpecHash,
            },
        };
        return WorkloadDesiredSpecFactory.Compute(
            wl,
            settings,
            resolved,
            bootstrap,
            StandInProviders.Kubernetes,
            DefaultWorkloadResourceNamer.Instance,
            GroupInstanceId,
            "com.reeve.matter",
            InstanceId,
            "install-1");
    }

    private static WorkloadDesiredSpec ComputeBluetooth()
    {
        var wl = new WorkloadManifest
        {
            Id = "bluetooth",
            DisplayName = "Bluetooth",
            Image = new WorkloadImage
            {
                Ref = "ghcr.io/reeve/bluetooth",
                Digest = BleDigest,
                Platforms = new[] { "linux/arm64" },
            },
            Kind = WorkloadKind.SingleNode,
            Network = new WorkloadNetwork { HostNetwork = true },
            Privileges = new WorkloadPrivileges
            {
                Capabilities = new[] { WorkloadCapability.NetAdmin, WorkloadCapability.NetRaw },
                HostDbus = true,
            },
            Volumes = new[]
            {
                new WorkloadVolume { Id = "bindkeys", MountPath = "/data", Size = "64Mi", Criticality = VolumeCriticality.Critical },
            },
            Health = new WorkloadHealth { Mode = new WorkloadHealthMode("adapter-session"), HeartbeatSeconds = 30 },
            Env = new[]
            {
                new WorkloadEnv { Name = "REEVE_GATEWAY_URL", From = "bootstrap:gatewayUrl" },
                new WorkloadEnv { Name = "REEVE_WORKLOAD_TOKEN", From = "bootstrap:workloadToken" },
            },
        };
        var resolved = WorkloadParameterResolver.Resolve(
            wl, new Dictionary<string, string?>(), StandInProviders.Kubernetes);
        var settings = new WorkloadOrchestratorSettings();
        var bootstrap = new WorkloadBootstrapContext
        {
            InstanceId = InstanceId,
            SecretName = "reeve-wl-ble-token",
            Values = new Dictionary<string, BootstrapValue>(StringComparer.Ordinal)
            {
                ["gatewayUrl"] = BootstrapValue.Literal($"wss://reeve.local/ws/workloads/{InstanceId:D}"),
                ["workloadToken"] = BootstrapValue.HostCredential("workload-token"),
                ["specHash"] = BootstrapValue.SpecHash,
            },
        };
        return WorkloadDesiredSpecFactory.Compute(
            wl,
            settings,
            resolved,
            bootstrap,
            StandInProviders.Kubernetes,
            DefaultWorkloadResourceNamer.Instance,
            GroupInstanceId,
            "com.reeve.bluetooth",
            InstanceId,
            "install-1");
    }
}
