using System.ComponentModel.DataAnnotations;

namespace Reeve.Workloads.Core;

/// <summary>Tunables for the retention of finished updates, bound from <c>Workloads:UpdateHistory</c>.</summary>
public sealed class WorkloadUpdateHistoryOptions
{
    public const string SectionName = "Workloads:UpdateHistory";

    /// <summary>How long a finished update is kept, in days. The newest update of each instance is kept at any
    /// age.</summary>
    [Range(1, 3650)]
    public int RetentionDays { get; set; } = 90;

    /// <summary>Sweep cadence in hours.</summary>
    [Range(1, 168)]
    public int SweepIntervalHours { get; set; } = 24;

    /// <summary>The retention as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan Retention => TimeSpan.FromDays(RetentionDays);

    /// <summary>The sweep cadence as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan SweepInterval => TimeSpan.FromHours(SweepIntervalHours);
}
