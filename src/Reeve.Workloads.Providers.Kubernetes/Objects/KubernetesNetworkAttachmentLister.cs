using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using Microsoft.Extensions.Logging;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal sealed class KubernetesNetworkAttachmentLister
{
    private const string MetadataKey = "metadata";
    private const string NetworkAttachmentGroup = "k8s.cni.cncf.io";
    private const string NetworkAttachmentVersion = "v1";
    private const string NetworkAttachmentPlural = "network-attachment-definitions";

    private readonly ILogger _logger;

    public KubernetesNetworkAttachmentLister(ILogger logger)
    {
        _logger = logger;
    }

    public async Task<KubernetesNetworkAttachmentListResult> ListAsync(
        IKubernetes client,
        string @namespace,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);

        object? raw;
        try
        {
            raw = await client.CustomObjects.ListNamespacedCustomObjectAsync(
                NetworkAttachmentGroup,
                NetworkAttachmentVersion,
                @namespace,
                NetworkAttachmentPlural,
                cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.NetworkAttachmentCrdNotFound(ex, KubernetesNetworkAttachmentUnavailableReasons.MultusNotInstalled);
            return KubernetesNetworkAttachmentListResult.Unavailable(
                KubernetesNetworkAttachmentUnavailableReasons.MultusNotInstalled);
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode == HttpStatusCode.Forbidden)
        {
            _logger.NetworkAttachmentReadRejected(ex, @namespace, KubernetesNetworkAttachmentUnavailableReasons.Forbidden);
            return KubernetesNetworkAttachmentListResult.Unavailable(
                KubernetesNetworkAttachmentUnavailableReasons.Forbidden);
        }
        catch (Exception ex)
        {
            _logger.NetworkAttachmentReadFailed(ex, @namespace, KubernetesNetworkAttachmentUnavailableReasons.ProviderUnavailable);
            return KubernetesNetworkAttachmentListResult.Unavailable(
                KubernetesNetworkAttachmentUnavailableReasons.ProviderUnavailable);
        }

        var items = ParseNetworkAttachments(raw);

        if (items is null)
        {
            _logger.NetworkAttachmentListingUnreadable(@namespace, KubernetesNetworkAttachmentUnavailableReasons.ProviderUnavailable);
            return KubernetesNetworkAttachmentListResult.Unavailable(
                KubernetesNetworkAttachmentUnavailableReasons.ProviderUnavailable);
        }

        return items.Count == 0
            ? KubernetesNetworkAttachmentListResult.Unavailable(
                KubernetesNetworkAttachmentUnavailableReasons.NoneInNamespace)
            : KubernetesNetworkAttachmentListResult.Populated(items);
    }

    private static List<KubernetesNetworkAttachment>? ParseNetworkAttachments(object? raw)
    {
        if (!TryAsJsonElement(raw, out var root) ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("items", out var list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var items = new List<KubernetesNetworkAttachment>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty(MetadataKey, out var metadata) ||
                metadata.ValueKind != JsonValueKind.Object ||
                !metadata.TryGetProperty("name", out var nameElement) ||
                nameElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = nameElement.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            items.Add(new KubernetesNetworkAttachment { Name = name });
        }

        return items;
    }

    private static bool TryAsJsonElement(object? raw, out JsonElement element)
    {
        element = default;
        switch (raw)
        {
            case null:
                return false;
            case JsonElement direct:
                element = direct;
                return true;
            case string json when !string.IsNullOrWhiteSpace(json):
                try
                {
                    using var document = JsonDocument.Parse(json);
                    element = document.RootElement.Clone();
                    return true;
                }
                catch (JsonException)
                {
                    return false;
                }

            default:
                return false;
        }
    }
}
