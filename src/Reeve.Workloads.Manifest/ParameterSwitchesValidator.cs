using Reeve.Workloads.Abstractions.Contracts.Deployment;

namespace Reeve.Workloads.Manifest;

internal static class ParameterSwitchesValidator
{
    internal static void Validate(WorkloadManifest wl, string path, List<DeploymentValidationError> errs)
    {
        var switchBySection = ValidateRevealedSections(wl.Parameters, path, errs);
        RejectNestedSwitches(wl.Parameters, path, errs);
        RejectRequiredParametersInGatedSections(wl.Parameters, switchBySection, path, errs);
    }

    private static Dictionary<string, string> ValidateRevealedSections(
        IReadOnlyList<WorkloadParameter> parameters, string path, List<DeploymentValidationError> errs)
    {
        var sections = parameters.Select(p => p.Section).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var switchBySection = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.Reveals is { } reveals)
                ValidateReveals(p, reveals, $"{path}.parameters[{i}].reveals", sections, switchBySection, errs);
        }
        return switchBySection;
    }

    private static void ValidateReveals(
        WorkloadParameter p, IReadOnlyDictionary<string, IReadOnlyList<string>> reveals, string revealsPath,
        HashSet<string> sections, Dictionary<string, string> switchBySection, List<DeploymentValidationError> errs)
    {
        foreach (var section in reveals.Values.SelectMany(names => names).Distinct(StringComparer.Ordinal))
        {
            if (!sections.Contains(section)) errs.Add(new(revealsPath, $"parameter '{p.Name}' reveals section '{section}', which no parameter of this workload declares.", DeploymentValidationCodes.RevealedSectionNotDeclared));
            if (string.Equals(section, p.Section, StringComparison.Ordinal)) errs.Add(new(revealsPath, $"parameter '{p.Name}' reveals its own section '{section}', which would hide the switch itself.", DeploymentValidationCodes.SwitchRevealsOwnSection));
            if (!switchBySection.TryAdd(section, p.Name)) errs.Add(new(revealsPath, $"section '{section}' is revealed by both '{switchBySection[section]}' and '{p.Name}'; a section has one switch.", DeploymentValidationCodes.SectionRevealedByTwoSwitches));
        }
    }

    private static void RejectNestedSwitches(
        IReadOnlyList<WorkloadParameter> parameters, string path, List<DeploymentValidationError> errs)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.Type != WorkloadParameterType.Enum || p.Reveals is null || !p.Reveals.Values.Any(names => names.Count > 0) || p.Section is not { } section)
                continue;

            if (FindRevealer(parameters, i, section) is { } other)
            {
                errs.Add(new($"{path}.parameters[{i}].section",
                    $"switch '{p.Name}' sits in section '{section}', which is revealed by parameter '{other.Name}'; nested switches are not supported.",
                    DeploymentValidationCodes.SwitchInGatedSection));
            }
        }
    }

    private static WorkloadParameter? FindRevealer(IReadOnlyList<WorkloadParameter> parameters, int switchIndex, string section)
    {
        for (var otherIndex = 0; otherIndex < parameters.Count; otherIndex++)
        {
            if (otherIndex == switchIndex) continue;
            var other = parameters[otherIndex];
            if (other.Reveals?.Values.Any(names => names.Contains(section, StringComparer.Ordinal)) == true)
                return other;
        }
        return null;
    }

    private static void RejectRequiredParametersInGatedSections(
        IReadOnlyList<WorkloadParameter> parameters, Dictionary<string, string> switchBySection, string path,
        List<DeploymentValidationError> errs)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.Required && p.Section is { } section && switchBySection.TryGetValue(section, out var switchName))
                errs.Add(new($"{path}.parameters[{i}].required", $"parameter '{p.Name}' is required but sits in section '{section}', which switch '{switchName}' can hide.", DeploymentValidationCodes.RequiredParameterInGatedSection));
        }
    }
}
