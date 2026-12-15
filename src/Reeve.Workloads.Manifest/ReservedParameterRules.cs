using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Domain.DesiredSpec;

namespace Reeve.Workloads.Manifest;

internal static class ReservedParameterRules
{
    internal static void Validate(
        WorkloadManifest workload, WorkloadParameter p, WorkloadParameterType expectedType, int index, string path,
        List<DeploymentValidationError> errs)
    {
        var requiredIsAllowed = WorkloadReservedParameters.OperatorRequirable.Contains(p.Name);
        var setsSwitchKey = p.Widget is not null || p.EnumLabels is not null || p.Reveals is not null;
        var violates = (p.Required && !requiredIsAllowed) || p.Type != expectedType || setsSwitchKey;
        if (violates)
        {
            errs.Add(new(
                $"{path}.parameters[{index}]",
                $"parameter '{p.Name}' reuses a reserved synthesized name; only 'default'/'hint' may be overridden, and 'required' only on {string.Join(", ", WorkloadReservedParameters.OperatorRequirable.Order(StringComparer.Ordinal))} (type and visibility, including 'widget', 'enumLabels' and 'reveals', are fixed).",
                DeploymentValidationCodes.ReservedParameterOverride));
        }

        if (string.Equals(p.Name, WorkloadParameterResolver.UserNamespaceParameterName, StringComparison.Ordinal)
            && p.Default is { } userNamespaceDefault
            && !(bool.TryParse(userNamespaceDefault, out var userNamespaceOn) && !userNamespaceOn))
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' may not change its default: the default stays 'false'.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }

        if (string.Equals(p.Name, WorkloadParameterResolver.AppArmorProfileParameterName, StringComparison.Ordinal)
            && p.Default is not null)
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' may not declare a default: which AppArmor profile a container runs under is the operator's choice.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }

        if (WorkloadReservedParameters.IsHostPortParameter(p.Name) && p.Default is not null)
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' may not declare a default: publishing a port on the host's interfaces is the operator's choice.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }

        if (WorkloadReservedParameters.IsExternalServiceParameter(p.Name) && p.Default is not null)
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' may not declare a default: how a workload's ports are published outside is the operator's choice.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }

        RejectSecondSuggestion(workload, p, index, path, errs);

        if (p.Name.StartsWith("existingClaim.", StringComparison.Ordinal) && p.Default is not null)
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' may not declare a default: a restore binding names an existing volume and only the operator may choose it.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }
    }

    private static void RejectSecondSuggestion(
        WorkloadManifest workload, WorkloadParameter p, int index, string path, List<DeploymentValidationError> errs)
    {
        var suggestedBy = p.Name switch
        {
            WorkloadParameterResolver.RunAsUserParameterName when workload.Privileges?.RunAsRoot == true => "privileges.runAsRoot",
            WorkloadParameterResolver.FsGroupParameterName when workload.Privileges?.FsGroup is not null => "privileges.fsGroup",
            _ => null,
        };
        if (suggestedBy is not null)
        {
            errs.Add(new($"{path}.parameters[{index}]",
                $"parameter '{p.Name}' is already suggested by {suggestedBy}; declare one or the other.",
                DeploymentValidationCodes.ReservedParameterOverride));
        }
    }
}
