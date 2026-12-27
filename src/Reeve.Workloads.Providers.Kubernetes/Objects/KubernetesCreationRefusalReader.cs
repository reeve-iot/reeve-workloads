using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal readonly record struct KubernetesCreationRefusal(string? Message, bool Forbidden);

internal static class KubernetesCreationRefusalReader
{
    private const string TemplateHashLabel = "pod-template-hash";

    public static async Task<KubernetesCreationRefusal> ReadAsync(
        IKubernetes client, string @namespace, string labelSelector, V1Deployment? deployment, V1PodList? pods,
        ILogger logger, CancellationToken ct)
    {
        if (deployment is null || pods is not { Items.Count: 0 } || !ReportsReplicaFailure(deployment))
        {
            return default;
        }

        var forbidden = false;
        var replicaSets = await KubernetesApiCalls.BestEffortAsync(
            () => client.AppsV1.ListNamespacedReplicaSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct),
            ex =>
            {
                forbidden = ex is HttpOperationException { Response.StatusCode: HttpStatusCode.Forbidden };
                logger.ReplicaSetListFailed(ex, labelSelector, @namespace);
            },
            ct).ConfigureAwait(false);

        return new KubernetesCreationRefusal(
            CurrentReplicaSet(deployment, replicaSets?.Items)?.Status?.Conditions?
                .FirstOrDefault(c => c is { Type: "ReplicaFailure", Status: "True", Reason: "FailedCreate" })?.Message,
            forbidden);
    }

    private static bool ReportsReplicaFailure(V1Deployment deployment)
        => deployment.Spec?.Replicas != 0
           && deployment.Metadata?.Generation is { } generation
           && deployment.Status?.ObservedGeneration >= generation
           && deployment.Status.Conditions?.Any(c => c is { Type: "ReplicaFailure", Status: "True" }) == true;

    private static V1ReplicaSet? CurrentReplicaSet(V1Deployment deployment, IList<V1ReplicaSet>? replicaSets)
    {
        var template = WithoutTemplateHash(deployment.Spec?.Template);
        return replicaSets?
            .Where(rs => rs.Metadata?.OwnerReferences?.Any(owner => owner.Uid == deployment.Metadata.Uid) == true)
            .OrderBy(rs => rs.Metadata.CreationTimestamp)
            .FirstOrDefault(rs => JsonNode.DeepEquals(WithoutTemplateHash(rs.Spec?.Template), template));
    }

    private static JsonNode? WithoutTemplateHash(V1PodTemplateSpec? template)
    {
        var node = template is null ? null : JsonNode.Parse(KubernetesJson.Serialize(template));
        (node?["metadata"]?["labels"] as JsonObject)?.Remove(TemplateHashLabel);
        return node;
    }
}
