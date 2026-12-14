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

    /// <summary>A user namespace was skipped because the workload binds a device on a provider that opens it only from a
    /// privileged container, and a privileged container in a user namespace holds no host privilege.</summary>
    [JsonStringEnumMemberName("devicePassthrough")]
    DevicePassthrough = 3,
}
