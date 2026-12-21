using System.Text.Json.Serialization;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Abstractions.Domain.DesiredSpec;

/// <summary>A feature a workload asked for that its desired spec does not carry, and why. The operator's stored value
/// stays as it is; only the effective spec falls back.</summary>
public sealed record WorkloadFeatureDegradation
{
    /// <summary>The feature that fell back.</summary>
    [JsonPropertyName("feature")]
    public required WorkloadFeature Feature { get; init; }

    /// <summary>Why it fell back.</summary>
    [JsonPropertyName("reason")]
    public required WorkloadDegradationReason Reason { get; init; }

    /// <summary>The operator-facing sentence: what was asked, what runs instead, and why.</summary>
    [JsonPropertyName("message")]
    public required string Message { get; init; }

    /// <summary>What the workload loses, from the feature catalog.</summary>
    [JsonPropertyName("weight")]
    public WorkloadFeatureWeight Weight => WorkloadFeatures.WeightOf(Feature);
}

/// <summary>Why a <see cref="WorkloadFeatureDegradation"/> happened.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkloadDegradationReason>))]
public enum WorkloadDegradationReason
{
    /// <summary>The workload's provider declares the feature unsupported.</summary>
    [JsonStringEnumMemberName("providerUnsupported")]
    ProviderUnsupported = 1,

    /// <summary>A user namespace was skipped because the workload runs on the host network.</summary>
    [JsonStringEnumMemberName("hostNetwork")]
    HostNetwork = 2,

    /// <summary>The workload binds a host device. A user namespace is skipped where the provider opens the device only
    /// from a privileged container, which holds no host privilege in a user namespace; replicas are skipped because the
    /// device belongs to one pod.</summary>
    [JsonStringEnumMemberName("devicePassthrough")]
    DevicePassthrough = 3,

    /// <summary>The workload mounts a persistent volume that only one pod may write, so it runs one replica.</summary>
    [JsonStringEnumMemberName("persistentVolume")]
    PersistentVolume = 4,

    /// <summary>The stored value is not one the library accepts, so the feature's fallback applies.</summary>
    [JsonStringEnumMemberName("invalidValue")]
    InvalidValue = 5,

    /// <summary>The workload's <c>unsupportedPodPatch</c> rewrites what the feature renders (for replicas: the replica
    /// count, the rollout strategy or the annotation a resume reads), so the feature's fallback applies.</summary>
    [JsonStringEnumMemberName("podPatch")]
    PodPatch = 6,

    /// <summary>The installation's provider settings turn the feature off.</summary>
    [JsonStringEnumMemberName("installationSetting")]
    InstallationSetting = 7,

    /// <summary>Applying the feature would grant more than the spec resolved.</summary>
    [JsonStringEnumMemberName("escalation")]
    Escalation = 8,

    /// <summary>The namespace's resource quota requires values the workload does not declare.</summary>
    [JsonStringEnumMemberName("resourceQuota")]
    ResourceQuota = 9,
}
