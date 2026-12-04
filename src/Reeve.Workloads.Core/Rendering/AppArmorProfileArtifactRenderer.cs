using System;
using System.Collections.Generic;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Rendering;

namespace Reeve.Workloads.Core.Rendering;

/// <summary>Renders the AppArmor profile a <c>hostDbus</c> workload runs under (<see cref="HostDbusAppArmorProfile"/>),
/// for the operator to load on every host or node that runs it. A workload without one renders a comment saying there
/// is nothing to load.</summary>
public sealed class AppArmorProfileArtifactRenderer : IWorkloadArtifactRenderer
{
    /// <summary>The format this renderer declares: <c>apparmor</c>.</summary>
    public static WorkloadArtifactFormatId FormatId { get; } = WorkloadArtifactFormatId.Parse("apparmor");

    /// <inheritdoc />
    public WorkloadArtifactFormatId Format => FormatId;

    /// <inheritdoc />
    /// <remarks>A profile confines a runtime; it does not declare one.</remarks>
    public bool IsSelfContained => false;

    /// <inheritdoc />
    public RenderedWorkloadArtifact Render(WorkloadDesiredSpec spec, WorkloadArtifactRenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(options);

        var priv = spec.Privileges;
        if (priv?.DbusAppArmorProfile is not { Length: > 0 } profile || priv.DbusDestinations.Count == 0)
        {
            return new RenderedWorkloadArtifact
            {
                Format = Format,
                PrimaryContent = "# " + spec.ResourceName
                    + " runs under the container runtime's default AppArmor profile. There is no profile to load.\n",
            };
        }

        return new RenderedWorkloadArtifact
        {
            Format = Format,
            PrimaryContent = HostDbusAppArmorProfile.Render(priv.DbusDestinations),
            Notes = new List<string>
            {
                ManualArtifactAppArmorNotes.LoadProfile(profile),
                "A container that runs privileged runs without AppArmor confinement and does not use this profile.",
            },
        };
    }
}
