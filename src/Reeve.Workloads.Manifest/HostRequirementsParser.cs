using System.Text.Json;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using static Reeve.Workloads.Manifest.ManifestFields;
using static Reeve.Workloads.Manifest.ManifestReader;

namespace Reeve.Workloads.Manifest;

internal static class HostRequirementsParser
{
    private static readonly HashSet<string> HostRequirementKeys = new(StringComparer.Ordinal) { "kind", "name", DescriptionKey };

    internal static List<HostRequirement> Parse(JsonElement wl, string parent, List<DeploymentValidationError> errs)
    {
        var path = $"{parent}.hostRequirements";
        var list = new List<HostRequirement>();
        foreach (var (hr, hrPath) in ObjectItems(wl, "hostRequirements", path, "hostRequirement", errs))
        {
            RejectUnknownKeys(hr, hrPath, HostRequirementKeys, errs);
            var kind = ReadRequiredEnum(hr, "kind", $"{hrPath}.kind", errs, ParseHostRequirementKind, HostRequirementKind.Multicast);
            var name = ReadOptionalStringChecked(hr, "name", $"{hrPath}.name", errs);

            if ((kind == HostRequirementKind.DbusService || kind == HostRequirementKind.KernelModule)
                && string.IsNullOrWhiteSpace(name))
            {
                errs.Add(new(
                    hrPath,
                    $"hostRequirement kind '{HostRequirementKindName(kind)}' must carry a 'name' (host requirements are mapped by name).",
                    DeploymentValidationCodes.MissingHostRequirementName));
            }

            list.Add(new HostRequirement
            {
                Kind = kind,
                Name = name,
                Description = ReadOptionalStringChecked(hr, DescriptionKey, $"{hrPath}.description", errs),
            });
        }
        return list;
    }

    private static HostRequirementKind? ParseHostRequirementKind(string? s) => s switch
    {
        "dbus-service" => HostRequirementKind.DbusService,
        "kernel-module" => HostRequirementKind.KernelModule,
        "udev-serial" => HostRequirementKind.UdevSerial,
        "multicast" => HostRequirementKind.Multicast,
        _ => null,
    };

    private static string HostRequirementKindName(HostRequirementKind kind) => kind switch
    {
        HostRequirementKind.DbusService => "dbus-service",
        HostRequirementKind.KernelModule => "kernel-module",
        HostRequirementKind.UdevSerial => "udev-serial",
        HostRequirementKind.Multicast => "multicast",
        _ => kind.ToString(),
    };
}
