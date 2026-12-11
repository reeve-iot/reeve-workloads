using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using k8s.Models;

namespace Reeve.Workloads.Providers.Kubernetes.Objects;

internal static class KubernetesWorkloadWatch
{
    public static async IAsyncEnumerable<WorkloadWatchEvent> StreamAsync(
        IKubernetes client,
        string @namespace,
        string labelSelector,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var deployments = await client.AppsV1
            .ListNamespacedDeploymentAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        var daemonSets = await client.AppsV1
            .ListNamespacedDaemonSetAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);
        var pods = await client.CoreV1
            .ListNamespacedPodAsync(@namespace, labelSelector: labelSelector, cancellationToken: ct).ConfigureAwait(false);

        yield return WorkloadWatchEvent.Synced();

        var channel = Channel.CreateUnbounded<WorkloadWatchEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token;

        void Fault(Exception ex)
        {
            var terminal = IsResourceVersionTooOld(ex)
                ? new WorkloadWatchResourceVersionTooOldException(
                    "Kubernetes watch resourceVersion expired (410 Gone) — a re-list is required.", ex)
                : ex;
            channel.Writer.TryComplete(terminal);
            linked.Cancel();
        }

        var deploymentWatch = client.AppsV1.WatchListNamespacedDeploymentAsync(
            @namespace, labelSelector: labelSelector, resourceVersion: deployments?.Metadata?.ResourceVersion,
            allowWatchBookmarks: true, onError: Fault, cancellationToken: token);
        var daemonSetWatch = client.AppsV1.WatchListNamespacedDaemonSetAsync(
            @namespace, labelSelector: labelSelector, resourceVersion: daemonSets?.Metadata?.ResourceVersion,
            allowWatchBookmarks: true, onError: Fault, cancellationToken: token);
        var podWatch = client.CoreV1.WatchListNamespacedPodAsync(
            @namespace, labelSelector: labelSelector, resourceVersion: pods?.Metadata?.ResourceVersion,
            allowWatchBookmarks: true, onError: Fault, cancellationToken: token);

        var pump = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(
                    PumpAsync(deploymentWatch, channel, Fault, token),
                    PumpAsync(daemonSetWatch, channel, Fault, token),
                    PumpAsync(podWatch, channel, Fault, token)).ConfigureAwait(false);

                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        try
        {
            await foreach (var ev in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                yield return ev;
            }
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(false);
            await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task PumpAsync<T>(
        IAsyncEnumerable<(WatchEventType Type, T Item)> stream,
        Channel<WorkloadWatchEvent> channel,
        Action<Exception> fault,
        CancellationToken token)
        where T : class, IKubernetesObject<V1ObjectMeta>
    {
        try
        {
            await foreach (var (type, item) in stream.WithCancellation(token).ConfigureAwait(false))
            {
                if (type == WatchEventType.Bookmark)
                {
                    continue;
                }

                var instanceId = KubernetesApiCalls.InstanceOf(item?.Metadata?.Labels);
                var resourceVersion = item?.Metadata?.ResourceVersion;
                await channel.Writer.WriteAsync(WorkloadWatchEvent.Changed(instanceId, resourceVersion), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            fault(ex);
        }
    }

    private static bool IsResourceVersionTooOld(Exception ex)
        => ex switch
        {
            WorkloadWatchResourceVersionTooOldException => true,
            KubernetesException ke when ke.Status is { } status
                && (status.Code == 410 || string.Equals(status.Reason, "Expired", StringComparison.OrdinalIgnoreCase)) => true,
            HttpOperationException hoe when hoe.Response?.StatusCode == HttpStatusCode.Gone => true,
            _ => ex.Message.Contains("too old resource version", StringComparison.OrdinalIgnoreCase),
        };
}
