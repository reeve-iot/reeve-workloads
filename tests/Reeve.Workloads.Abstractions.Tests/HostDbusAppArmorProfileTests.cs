using AwesomeAssertions;
using Reeve.Workloads.Abstractions.Contracts;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Domain;

namespace Reeve.Workloads.Abstractions.Tests;

public sealed class HostDbusAppArmorProfileTests
{
    [Theory]
    [InlineData("org.bluez")]
    [InlineData("org.freedesktop.NetworkManager")]
    [InlineData("com.example.my-service_2")]
    public void A_well_known_bus_name_is_an_allowed_destination(string name)
        => HostDbusAppArmorProfile.IsAllowedDestination(name).Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bluetoothd")]
    [InlineData(":1.42")]
    [InlineData("org.freedesktop.DBus")]
    [InlineData("org..bluez")]
    [InlineData("org.1bluez")]
    [InlineData("org.bluez*")]
    [InlineData("org.bluez,")]
    [InlineData("org.bluez peer=(label=unconfined)")]
    [InlineData("org.bl/uez")]
    public void Anything_else_is_refused(string? name)
        => HostDbusAppArmorProfile.IsAllowedDestination(name).Should().BeFalse();

    [Fact]
    public void A_bus_name_longer_than_the_bus_accepts_is_refused()
        => HostDbusAppArmorProfile.IsAllowedDestination("org." + new string('a', 252)).Should().BeFalse();

    [Fact]
    public void Workloads_calling_the_same_services_share_one_profile_whatever_the_order()
        => HostDbusAppArmorProfile.NameFor(["org.freedesktop.NetworkManager", "org.bluez", "org.bluez"])
            .Should().Be(HostDbusAppArmorProfile.NameFor(["org.bluez", "org.freedesktop.NetworkManager"]))
            .And.Be("reeve-dbus-v1-org.bluez+org.freedesktop.NetworkManager");

    [Fact]
    public void The_profile_lets_the_workload_call_its_destinations_and_the_bus_and_receive_from_anyone()
    {
        var text = HostDbusAppArmorProfile.Render(["org.bluez", "org.freedesktop.NetworkManager"]);
        var dbusRules = DbusRules(text);

        dbusRules.Should().Equal(
            "dbus send bus=system path=/org/freedesktop/DBus interface=org.freedesktop.DBus "
            + "member={Hello,AddMatch,RemoveMatch,GetNameOwner,NameHasOwner,ListNames} peer=(name=org.freedesktop.DBus),",
            "dbus send bus=system peer=(name=org.bluez),",
            "dbus send bus=system peer=(name=org.freedesktop.NetworkManager),",
            "dbus receive bus=system,");
    }

    [Fact]
    public void The_profile_is_declared_under_its_name_and_keeps_the_runtime_default_confinement()
    {
        var text = HostDbusAppArmorProfile.Render(["org.bluez"]);
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();

        lines.Should().Contain("profile reeve-dbus-v1-org.bluez flags=(attach_disconnected,mediate_deleted) {");
        lines.Should().Contain("deny mount,");
        lines.Should().Contain("deny /sys/kernel/security/** rwklx,");
        lines.Should().Contain("deny @{PROC}/sysrq-trigger rwklx,");
        lines.Should().Contain("signal (send,receive) peer=reeve-dbus-v1-org.bluez,");
        lines.Should().NotContain(l => l.StartsWith("change_profile", StringComparison.Ordinal));
    }

    [Fact]
    public void A_profile_without_destinations_or_with_a_refused_one_is_not_rendered()
    {
        var empty = () => HostDbusAppArmorProfile.Render([]);
        var refused = () => HostDbusAppArmorProfile.NameFor(["org.bluez", "org.freedesktop.DBus"]);

        empty.Should().Throw<ArgumentException>();
        refused.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Adding_a_dbus_destination_is_an_escalation_and_dropping_one_a_narrowing()
    {
        var bluez = Requirements("org.bluez");
        var both = Requirements("org.bluez", "org.freedesktop.NetworkManager");

        WorkloadPrivilegeRequirements.Compare(bluez, both).Security.Should().Be(RequirementChangeKind.Escalation);
        WorkloadPrivilegeRequirements.Compare(both, bluez).Security.Should().Be(RequirementChangeKind.Narrowing);
    }

    [Fact]
    public void A_consent_covers_only_the_dbus_destinations_it_names()
    {
        var consented = Requirements("org.bluez");

        consented.Covers(Requirements("org.bluez"), out _).Should().BeTrue();
        consented.Covers(Requirements("org.bluez", "org.freedesktop.login1"), out var violations).Should().BeFalse();
        violations.Should().ContainSingle().Which.Should().Contain("org.freedesktop.login1");
    }

    [Fact]
    public void The_fingerprint_moves_with_the_destinations()
    {
        Requirements("org.bluez").Fingerprint().Should().NotBe(Requirements("org.freedesktop.login1").Fingerprint());
        Requirements("org.bluez").Fingerprint().Should().NotBe(Requirements().Fingerprint());
    }

    private static WorkloadPrivilegeRequirements Requirements(params string[] destinations)
        => new()
        {
            Kind = WorkloadKind.SingleNode,
            HostDbus = true,
            DbusPaths = new HashSet<string> { "/run/dbus" },
            DbusDestinations = new HashSet<string>(destinations),
        };

    private static List<string> DbusRules(string profile)
        => profile.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("dbus ", StringComparison.Ordinal))
            .ToList();
}
