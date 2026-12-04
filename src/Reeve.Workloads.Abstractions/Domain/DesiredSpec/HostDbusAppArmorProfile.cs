using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Reeve.Workloads.Abstractions.Domain.DesiredSpec;

/// <summary>The AppArmor profile a <c>privileges.hostDbus</c> workload runs under on a host whose system bus enforces
/// AppArmor D-Bus mediation. It holds the rules of the container runtime's default profile and adds D-Bus on the
/// system bus: the calls a client makes to the bus itself, every call to the workload's declared destinations (the
/// names of its <c>dbus-service</c> host requirements), and receiving any message. Requested replies are never
/// mediated, so they need no rule.</summary>
/// <remarks>The profile is not loaded by Reeve. The operator loads it on every Docker host or Kubernetes node that
/// runs the workload, under the name <see cref="NameFor"/> gives; the rules are versioned in that name, so a change
/// to them is a new profile rather than a silent change to a loaded one.</remarks>
public static class HostDbusAppArmorProfile
{
    /// <summary>The longest profile name accepted. A workload whose destinations would make a longer name is refused
    /// by the manifest parser.</summary>
    public const int MaxNameLength = 255;

    /// <summary>The longest D-Bus name the bus accepts.</summary>
    public const int MaxBusNameLength = 255;

    /// <summary>The bus driver's own name. It is never a destination: the profile grants the bus calls a client
    /// needs and nothing else on it.</summary>
    public const string BusDriverName = "org.freedesktop.DBus";

    private const string NamePrefix = "reeve-dbus-v1-";

    private static readonly string[] BusDriverMembers =
        ["Hello", "AddMatch", "RemoveMatch", "GetNameOwner", "NameHasOwner", "ListNames"];

    /// <summary>True when <paramref name="name"/> is a well-known D-Bus name a workload may declare as a destination:
    /// two or more dot-separated elements of ASCII letters, digits, <c>_</c> and <c>-</c>, none starting with a digit,
    /// at most <see cref="MaxBusNameLength"/> characters, and not the bus driver's own name. A unique name
    /// (<c>:1.42</c>) is refused because it changes every time the service restarts.</summary>
    public static bool IsAllowedDestination(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxBusNameLength
            || string.Equals(name, BusDriverName, StringComparison.Ordinal))
        {
            return false;
        }

        var elements = name.Split('.');
        if (elements.Length < 2)
        {
            return false;
        }

        foreach (var element in elements)
        {
            if (element.Length == 0 || char.IsAsciiDigit(element[0]))
            {
                return false;
            }

            foreach (var c in element)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The profile name for <paramref name="destinations"/>: <c>reeve-dbus-v1-</c> followed by the distinct
    /// names in ordinal order, joined with <c>+</c>, for example <c>reeve-dbus-v1-org.bluez</c>. Workloads that
    /// call the same services share one profile.</summary>
    public static string NameFor(IEnumerable<string> destinations)
    {
        var names = Normalize(destinations);
        return NamePrefix + string.Join('+', names);
    }

    /// <summary>The profile text for <paramref name="destinations"/>, ready to save under <c>/etc/apparmor.d</c> and
    /// load with <c>apparmor_parser -r</c>.</summary>
    public static string Render(IEnumerable<string> destinations)
    {
        var names = Normalize(destinations);
        var name = NamePrefix + string.Join('+', names);

        var sb = new StringBuilder();
        sb.Append("#include <tunables/global>\n");
        sb.Append('\n');
        sb.Append("profile ").Append(name).Append(" flags=(attach_disconnected,mediate_deleted) {\n");
        sb.Append("  #include <abstractions/base>\n");
        sb.Append('\n');
        sb.Append("  network,\n");
        sb.Append("  deny network alg,\n");
        sb.Append("  deny network vsock,\n");
        sb.Append("  capability,\n");
        sb.Append("  file,\n");
        sb.Append("  umount,\n");
        sb.Append("  signal (receive) peer=unconfined,\n");
        sb.Append("  signal (receive) peer=runc,\n");
        sb.Append("  signal (receive) peer=crun,\n");
        sb.Append("  signal (send,receive) peer=").Append(name).Append(",\n");
        sb.Append("  signal (send,receive) peer=").Append(name).Append("//&unconfined,\n");
        sb.Append('\n');
        sb.Append("  deny @{PROC}/* w,\n");
        sb.Append("  deny @{PROC}/{[^1-9/],[^1-9/][^0-9/],[^1-9s/][^0-9y/][^0-9s/],[^1-9/][^0-9/][^0-9/][^0-9/]*}/** w,\n");
        sb.Append("  deny @{PROC}/sys/[^k]** w,\n");
        sb.Append("  deny @{PROC}/sys/kernel/{?,??,[^s][^h][^m]**} w,\n");
        sb.Append("  deny @{PROC}/sysrq-trigger rwklx,\n");
        sb.Append("  deny @{PROC}/kcore rwklx,\n");
        sb.Append('\n');
        sb.Append("  deny mount,\n");
        sb.Append('\n');
        sb.Append("  deny /sys/[^f]*/** wklx,\n");
        sb.Append("  deny /sys/f[^s]*/** wklx,\n");
        sb.Append("  deny /sys/fs/[^c]*/** wklx,\n");
        sb.Append("  deny /sys/fs/c[^g]*/** wklx,\n");
        sb.Append("  deny /sys/fs/cg[^r]*/** wklx,\n");
        sb.Append("  deny /sys/firmware/** rwklx,\n");
        sb.Append("  deny /sys/devices/virtual/powercap/** rwklx,\n");
        sb.Append("  deny /sys/kernel/security/** rwklx,\n");
        sb.Append('\n');
        sb.Append("  ptrace (trace,tracedby,read,readby) peer=").Append(name).Append(",\n");
        sb.Append("  ptrace (trace,tracedby,read,readby) peer=").Append(name).Append("//&unconfined,\n");
        sb.Append('\n');
        sb.Append("  dbus send bus=system path=/org/freedesktop/DBus interface=").Append(BusDriverName)
            .Append(" member={").Append(string.Join(',', BusDriverMembers)).Append("} peer=(name=")
            .Append(BusDriverName).Append("),\n");
        foreach (var destination in names)
        {
            sb.Append("  dbus send bus=system peer=(name=").Append(destination).Append("),\n");
        }

        sb.Append("  dbus receive bus=system,\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    private static IReadOnlyList<string> Normalize(IEnumerable<string> destinations)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        var names = destinations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            throw new ArgumentException("A host D-Bus profile needs at least one destination.", nameof(destinations));
        }

        foreach (var name in names)
        {
            if (!IsAllowedDestination(name))
            {
                throw new ArgumentException($"'{name}' is not a well-known D-Bus name a workload may call.", nameof(destinations));
            }
        }

        return names;
    }
}
