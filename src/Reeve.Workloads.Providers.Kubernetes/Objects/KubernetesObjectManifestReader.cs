using System;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesObjectManifestReader
{
    private const string MetadataKey = "metadata";

    private readonly ILogger _logger;

    public KubernetesObjectManifestReader(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<string?> ReadAsync(
        IKubernetes client, string @namespace, KubernetesObjectKind kind, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        try
        {
            object? live = kind switch
            {
                KubernetesObjectKind.Deployment =>
                    await client.AppsV1.ReadNamespacedDeploymentAsync(name, @namespace, cancellationToken: ct).ConfigureAwait(false),
                KubernetesObjectKind.DaemonSet =>
                    await client.AppsV1.ReadNamespacedDaemonSetAsync(name, @namespace, cancellationToken: ct).ConfigureAwait(false),
                KubernetesObjectKind.Service =>
                    await client.CoreV1.ReadNamespacedServiceAsync(name, @namespace, cancellationToken: ct).ConfigureAwait(false),
                KubernetesObjectKind.Secret =>
                    await client.CoreV1.ReadNamespacedSecretAsync(name, @namespace, cancellationToken: ct).ConfigureAwait(false),
                KubernetesObjectKind.PersistentVolumeClaim =>
                    await client.CoreV1.ReadNamespacedPersistentVolumeClaimAsync(name, @namespace, cancellationToken: ct).ConfigureAwait(false),
                _ => null,
            };

            return live is null ? null : SanitizeForApply(KubernetesJson.Serialize(live), kind);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.OwnershipHandoverReadFailed(ex, kind, name, @namespace);
            return null;
        }
    }

    private static string SanitizeForApply(string liveJson, KubernetesObjectKind kind)
    {
        using var doc = JsonDocument.Parse(liveJson);
        var root = doc.RootElement;

        var (apiVersion, kindName) = kind switch
        {
            KubernetesObjectKind.Deployment => ("apps/v1", "Deployment"),
            KubernetesObjectKind.DaemonSet => ("apps/v1", "DaemonSet"),
            KubernetesObjectKind.Service => ("v1", "Service"),
            KubernetesObjectKind.Secret => ("v1", "Secret"),
            KubernetesObjectKind.PersistentVolumeClaim => ("v1", "PersistentVolumeClaim"),
            _ => ("v1", kind.ToString()),
        };

        var buffer = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("apiVersion", apiVersion);
            writer.WriteString("kind", kindName);

            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals("apiVersion") || property.NameEquals("kind") || property.NameEquals("status"))
                {
                    continue;
                }

                if (property.NameEquals(MetadataKey) && property.Value.ValueKind == JsonValueKind.Object)
                {
                    writer.WritePropertyName(property.Name);
                    WriteSanitizedMetadata(writer, property.Value);
                    continue;
                }

                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteSanitizedMetadata(Utf8JsonWriter writer, JsonElement metadata)
    {
        writer.WriteStartObject();
        foreach (var property in metadata.EnumerateObject())
        {
            if (property.NameEquals("managedFields")
                || property.NameEquals("resourceVersion")
                || property.NameEquals("uid")
                || property.NameEquals("generation")
                || property.NameEquals("creationTimestamp")
                || property.NameEquals("selfLink"))
            {
                continue;
            }

            property.WriteTo(writer);
        }

        writer.WriteEndObject();
    }
}
