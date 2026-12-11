using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesSecretValues
{
    public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(
        IKubernetes client, string @namespace, string secretName, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(keys);

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var secret = await client.CoreV1.ReadNamespacedSecretAsync(secretName, @namespace, cancellationToken: ct)
                .ConfigureAwait(false);

            foreach (var key in keys)
            {
                if (secret.Data is { } data && data.TryGetValue(key, out var bytes) && bytes is not null)
                {
                    values[key] = System.Text.Encoding.UTF8.GetString(bytes);
                }
            }

            return values;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return values;
        }
    }
}
