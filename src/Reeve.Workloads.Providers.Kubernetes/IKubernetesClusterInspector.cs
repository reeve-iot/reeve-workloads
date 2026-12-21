using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using k8s;

namespace Reeve.Workloads.Providers.Kubernetes;

internal interface IKubernetesClusterInspector
{
    Task<KubernetesClusterInspection> InspectAsync(IKubernetes client, string @namespace, CancellationToken ct);

    Task<NamespaceResourceConstraints?> ReadResourceConstraintsAsync(IKubernetes client, string @namespace, CancellationToken ct);

    Task<IReadOnlyDictionary<FillResource, long>> ReadOwnResourceUsageAsync(
        IKubernetes client, string @namespace, IReadOnlyDictionary<string, string> instanceSelector, CancellationToken ct);
}
