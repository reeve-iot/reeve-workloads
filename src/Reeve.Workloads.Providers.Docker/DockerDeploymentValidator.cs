using System.Collections.Generic;
using System.Linq;
using Reeve.Workloads.Abstractions.Contracts.Deployment;
using Reeve.Workloads.Abstractions.Domain.DesiredSpec;
using Reeve.Workloads.Abstractions.Providers;

namespace Reeve.Workloads.Providers.Docker;

internal sealed class DockerDeploymentValidator : IDockerDeploymentValidator
{
    public const string PerNodeRejectionId = "docker-rejects-per-node";

    public const string ScanPerNodeRejectionId = "docker-rejects-scan-per-node";

    public const string UnsupportedPodPatchRejectionId = "docker-rejects-unsupported-pod-patch";

    public const string OperatorConfigMapRejectionId = "docker-rejects-operator-configmap";

    public const string HttpHealthRejectionId = "docker-rejects-http-health";

    public const string DiskScratchRejectionId = "docker-rejects-disk-scratch";

    private const string NotFromFactory =
        "The spec factory of this release falls back from this on docker, so the spec was computed elsewhere: frozen by an update that started under an earlier release, or written by hand.";

    private const string Recompute = "Start the update again so this release recomputes the spec for the docker provider.";

    public IReadOnlyList<PreflightCheck> Validate(WorkloadDesiredSpec spec)
    {
        System.ArgumentNullException.ThrowIfNull(spec);

        var checks = new List<PreflightCheck>(capacity: 5);

        if (spec.Kind == WorkloadKind.PerNode)
        {
            checks.Add(Refuse(PerNodeRejectionId, "The spec is 'per-node' (one replica on every matching node)."));
        }

        if (spec.Kind == WorkloadKind.ScanPerNode && !SkipsScan(spec))
        {
            checks.Add(Refuse(ScanPerNodeRejectionId, "The spec is 'scan-per-node' (a run-once job on every matching node) and does not record the scan as skipped."));
        }

        if (spec.UnsupportedPodPatch is not null)
        {
            checks.Add(Refuse(UnsupportedPodPatchRejectionId, "The spec carries an 'unsupportedPodPatch', a patch against a Kubernetes pod spec."));
        }

        var operatorMounts = spec.ConfigMapMounts
            .Where(m => !string.IsNullOrWhiteSpace(m.ConfigMapName))
            .ToList();
        if (operatorMounts.Count > 0)
        {
            var names = string.Join(", ", operatorMounts.Select(m => $"'{m.ConfigMapName}' at {m.MountPath}"));
            checks.Add(Refuse(OperatorConfigMapRejectionId, $"The spec mounts an operator-provided ConfigMap ({names}), which has no docker equivalent."));
        }

        if (spec.Health.Mode == WorkloadHealthMode.Http)
        {
            checks.Add(Refuse(HttpHealthRejectionId, "The spec asks for 'http' health, which the docker provider cannot probe."));
        }

        foreach (var scratch in spec.ScratchMounts.Where(m => m.Medium == ScratchMedium.Disk))
        {
            checks.Add(PreflightCheck.Fail(
                DiskScratchRejectionId, PreflightSeverity.Error, DiskScratchMessage(scratch),
                fixSnippet: "Run the module on Kubernetes, or ask its publisher for a memory scratch directory."));
        }

        return checks;
    }

    internal static string DiskScratchMessage(ResolvedScratchMount scratch)
        => $"The module declares a disk scratch directory at {scratch.MountPath} limited to {scratch.Size}, which the Docker provider cannot bound: "
            + "a docker volume has no size limit and a tmpfs is memory. The module cannot run on docker as published; "
            + "run it on Kubernetes, or ask its publisher for a memory scratch directory.";

    internal static bool SkipsScan(WorkloadDesiredSpec spec)
        => spec.Kind == WorkloadKind.ScanPerNode
            && spec.Degradations.Any(degradation => degradation.Feature == WorkloadFeature.ScanPerNode);

    private static PreflightCheck Refuse(string id, string what)
        => PreflightCheck.Fail(id, PreflightSeverity.Error, $"{what} {NotFromFactory}", fixSnippet: Recompute);
}
