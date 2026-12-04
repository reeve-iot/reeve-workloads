namespace Reeve.Workloads.Core.Rendering;

/// <summary>The one producer of the operator note the artifact renderers append for a workload that runs under a
/// Reeve AppArmor profile, shared so the instruction cannot drift between formats.</summary>
public static class ManualArtifactAppArmorNotes
{
    /// <summary>The instruction to load <paramref name="profile"/> on every host or node that runs the workload.</summary>
    public static string LoadProfile(string profile)
    {
        ArgumentException.ThrowIfNullOrEmpty(profile);

        return
            $"APPARMOR: this workload runs under the AppArmor profile '{profile}', which lets it use the host's D-Bus. "
            + "On every host or node with AppArmor that runs it, save the profile from the 'apparmor' artifact as "
            + $"/etc/apparmor.d/{profile} and load it with `apparmor_parser -r -W /etc/apparmor.d/{profile}` before "
            + "deploying; the container does not start where it is missing. Docker ignores the profile on a host "
            + "without AppArmor; Kubernetes refuses the pod on such a node, so set security.hostDbusAppArmor to false "
            + "for a workload that runs there.";
    }
}
