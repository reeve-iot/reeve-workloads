using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Reeve.Workloads.Abstractions;

namespace Reeve.Workloads.Core;

internal sealed class WorkloadUpdateHistoryUnit(
    IServiceScopeFactory scopeFactory,
    IWorkloadClock clock,
    IOptions<WorkloadUpdateHistoryOptions> options,
    ILogger<WorkloadUpdateHistoryUnit> logger) : IWorkloadEngineUnit
{
    public const string Key = "workload-update-history";

    private readonly WorkloadUpdateHistoryOptions _options = options.Value;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    string IWorkloadEngineUnit.Key => Key;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_loop is not null)
        {
            return Task.CompletedTask;
        }

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = _cts.Token;
        _loop = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(_options.SweepInterval);
            do
            {
                try
                {
                    await SweepAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Update-history sweep tick failed.");
                }
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }, token);

        logger.UpdateHistorySweepStarted(_options.RetentionDays, _options.SweepInterval);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }

        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.UtcNow - _options.Retention;
        var scope = scopeFactory.CreateAsyncScope();
        await using var scopeLifetime = scope.ConfigureAwait(false);
        var intents = scope.ServiceProvider.GetRequiredService<IWorkloadUpdateIntentRepository>();

        var deleted = await intents.DeleteFinishedBeforeAsync(cutoff, cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
        {
            logger.UpdateHistoryDeleted(deleted, _options.RetentionDays);
        }
    }
}

internal static partial class WorkloadUpdateHistoryUnitLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Update-history sweep started (retention {RetentionDays}d, interval {Interval}).")]
    internal static partial void UpdateHistorySweepStarted(this ILogger logger, int retentionDays, TimeSpan interval);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Update-history sweep deleted {Count} finished update(s) older than {RetentionDays}d.")]
    internal static partial void UpdateHistoryDeleted(this ILogger logger, int count, int retentionDays);
}
