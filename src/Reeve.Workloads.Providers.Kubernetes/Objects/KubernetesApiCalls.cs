using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using k8s.Autorest;
using Reeve.Workloads.Abstractions.Domain;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesApiCalls
{
    public const string BackgroundPropagation = "Background";

    public static async Task IgnoreNotFound(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
        }
    }

    public static async Task<T?> BestEffortAsync<T>(Func<Task<T>> read, Action<Exception> onFailure, CancellationToken ct)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            onFailure(ex);
            return null;
        }
    }

    public static string LabelSelector(IReadOnlyDictionary<string, string> selectorLabels)
        => string.Join(
            ',',
            selectorLabels
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value}"));

    public static Guid? InstanceOf(IDictionary<string, string>? labels)
    {
        if (labels is not null
            && labels.TryGetValue(WorkloadResourceLabels.InstanceLabelKey, out var value)
            && Guid.TryParse(value, out var id))
        {
            return id;
        }

        return null;
    }
}
