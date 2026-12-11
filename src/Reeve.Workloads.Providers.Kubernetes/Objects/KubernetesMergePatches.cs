using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using k8s.Models;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesMergePatches
{
    private const string MetadataKey = "metadata";
    private const string SpecKey = "spec";

    public static V1Patch Replicas(int replicas) => Merge(
        new JsonObject { [SpecKey] = new JsonObject { ["replicas"] = replicas } });

    public static V1Patch JobSuspend(bool suspended) => Merge(
        new JsonObject { [SpecKey] = new JsonObject { ["suspend"] = suspended } });

    public static V1Patch DaemonSetSuspend(string selectorKey, bool suspended) => Merge(new JsonObject
    {
        [SpecKey] = new JsonObject
        {
            ["template"] = new JsonObject
            {
                [SpecKey] = new JsonObject
                {
                    ["nodeSelector"] = new JsonObject { [selectorKey] = suspended ? "true" : null },
                },
            },
        },
    });

    public static V1Patch Labels(IDictionary<string, string> labels) => Merge(
        new JsonObject { [MetadataKey] = new JsonObject { ["labels"] = StringMap(labels) } });

    public static V1Patch StorageRequest(string? storage) => Merge(new JsonObject
    {
        [SpecKey] = new JsonObject
        {
            ["resources"] = new JsonObject
            {
                ["requests"] = new JsonObject { ["storage"] = storage },
            },
        },
    });

    public static V1Patch Metadata(
        IReadOnlyDictionary<string, string> labelsToSet,
        IReadOnlyList<string> labelsToRemove,
        IReadOnlyList<string> annotationsToRemove)
    {
        var labels = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in labelsToSet)
        {
            labels[kv.Key] = kv.Value;
        }

        foreach (var key in labelsToRemove)
        {
            labels[key] = null;
        }

        var annotations = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in annotationsToRemove)
        {
            annotations[key] = null;
        }

        var metadata = new JsonObject { ["labels"] = StringMap(labels) };
        if (annotations.Count > 0)
        {
            metadata["annotations"] = StringMap(annotations);
        }

        return Merge(new JsonObject { [MetadataKey] = metadata });
    }

    private static V1Patch Merge(JsonObject body) => new(body.ToJsonString(), V1Patch.PatchType.MergePatch);

    private static JsonObject StringMap<TValue>(IEnumerable<KeyValuePair<string, TValue>> entries)
        where TValue : class?
    {
        var map = new JsonObject();
        foreach (var (key, value) in entries)
        {
            map[key] = value is string text ? JsonValue.Create(text) : null;
        }

        return map;
    }
}
