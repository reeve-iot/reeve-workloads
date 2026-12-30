using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Reeve.Workloads.Abstractions;
using Reeve.Workloads.Abstractions.Domain.Entities;
using Reeve.Workloads.Core;
using Reeve.Workloads.Core.Tests.Hosting;
using Xunit;

namespace Reeve.Workloads.Core.Tests;

public sealed class WorkloadUpdateHistoryUnitTests
{
    private static readonly DateTimeOffset T0 = new(2026, 7, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_sweep_deletes_what_finished_more_than_90_days_ago_by_default()
    {
        var repository = new RecordingIntentRepository();
        var unit = Build(repository, new WorkloadUpdateHistoryOptions());

        await unit.SweepAsync(TestContext.Current.CancellationToken);

        repository.Cutoffs.Should().Equal(T0.AddDays(-90));
    }

    [Fact]
    public async Task A_sweep_uses_the_configured_retention()
    {
        var repository = new RecordingIntentRepository();
        var unit = Build(repository, new WorkloadUpdateHistoryOptions { RetentionDays = 30 });

        await unit.SweepAsync(TestContext.Current.CancellationToken);

        repository.Cutoffs.Should().Equal(T0.AddDays(-30));
    }

    [Fact]
    public async Task StartAsync_sweeps_and_StopAsync_ends_the_loop()
    {
        var repository = new HoldingIntentRepository();
        var unit = Build(repository, new WorkloadUpdateHistoryOptions());

        await unit.StartAsync(TestContext.Current.CancellationToken);
        var sweep = await repository.FirstSweep.WaitAsync(TestContext.Current.CancellationToken);
        await unit.StopAsync(TestContext.Current.CancellationToken);

        sweep.IsCancellationRequested.Should().BeTrue();
        repository.RunningSweeps.Should().Be(0);
    }

    [Fact]
    public async Task A_second_StartAsync_does_not_start_a_second_loop()
    {
        var repository = new HoldingIntentRepository();
        var unit = Build(repository, new WorkloadUpdateHistoryOptions());

        await unit.StartAsync(TestContext.Current.CancellationToken);
        var sweep = await repository.FirstSweep.WaitAsync(TestContext.Current.CancellationToken);
        await unit.StartAsync(TestContext.Current.CancellationToken);
        await unit.StopAsync(TestContext.Current.CancellationToken);

        sweep.IsCancellationRequested.Should().BeTrue("the one loop that was started is the one that is stopped");
    }

    [Fact]
    public async Task StopAsync_is_idempotent_and_safe_before_start()
    {
        var unit = Build(new HoldingIntentRepository(), new WorkloadUpdateHistoryOptions());

        await unit.StopAsync(TestContext.Current.CancellationToken);
        await unit.StartAsync(TestContext.Current.CancellationToken);
        await unit.StopAsync(TestContext.Current.CancellationToken);
        await unit.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_failed_sweep_is_logged_and_does_not_break_the_unit()
    {
        var repository = new ThrowingIntentRepository();
        var logger = new RecordingLogger<WorkloadUpdateHistoryUnit>();
        var unit = Build(repository, new WorkloadUpdateHistoryOptions(), logger);

        await unit.StartAsync(TestContext.Current.CancellationToken);
        await repository.FirstSweep.WaitAsync(TestContext.Current.CancellationToken);
        await unit.StopAsync(TestContext.Current.CancellationToken);

        logger.Entries.Should().ContainSingle(entry => entry.Level == LogLevel.Error)
            .Which.Exception.Should().BeSameAs(repository.Failure);
    }

    [Fact]
    public async Task A_sweep_that_deletes_logs_the_number_deleted()
    {
        var logger = new RecordingLogger<WorkloadUpdateHistoryUnit>();
        var unit = Build(new RecordingIntentRepository(deleted: 7), new WorkloadUpdateHistoryOptions(), logger);

        await unit.SweepAsync(TestContext.Current.CancellationToken);

        var entry = logger.Entries.Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Information);
        entry.Text.Should().Contain(" 7 ");
    }

    [Fact]
    public async Task A_sweep_that_deletes_nothing_logs_nothing()
    {
        var logger = new RecordingLogger<WorkloadUpdateHistoryUnit>();
        var unit = Build(new RecordingIntentRepository(deleted: 0), new WorkloadUpdateHistoryOptions(), logger);

        await unit.SweepAsync(TestContext.Current.CancellationToken);

        logger.Entries.Should().BeEmpty();
    }

    private static WorkloadUpdateHistoryUnit Build(
        IWorkloadUpdateIntentRepository repository,
        WorkloadUpdateHistoryOptions options,
        ILogger<WorkloadUpdateHistoryUnit>? logger = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => repository);
        var provider = services.BuildServiceProvider();

        return new WorkloadUpdateHistoryUnit(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FixedClock(T0),
            Options.Create(options),
            logger ?? NullLogger<WorkloadUpdateHistoryUnit>.Instance);
    }

    private sealed class RecordingIntentRepository(int deleted = 1) : StubIntentRepository
    {
        public List<DateTimeOffset> Cutoffs { get; } = [];

        public override Task<int> DeleteFinishedBeforeAsync(
            DateTimeOffset cutoffUtc,
            CancellationToken cancellationToken = default)
        {
            Cutoffs.Add(cutoffUtc);
            return Task.FromResult(deleted);
        }
    }

    private sealed class HoldingIntentRepository : StubIntentRepository
    {
        private readonly TaskCompletionSource<CancellationToken> _firstSweep =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _runningSweeps;

        public Task<CancellationToken> FirstSweep => _firstSweep.Task;

        public int RunningSweeps => Volatile.Read(ref _runningSweeps);

        public override async Task<int> DeleteFinishedBeforeAsync(
            DateTimeOffset cutoffUtc,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _runningSweeps);
            _firstSweep.TrySetResult(cancellationToken);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            finally
            {
                Interlocked.Decrement(ref _runningSweeps);
            }
        }
    }

    private sealed class ThrowingIntentRepository : StubIntentRepository
    {
        private readonly TaskCompletionSource _firstSweep = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public InvalidOperationException Failure { get; } = new("the store is unavailable");

        public Task FirstSweep => _firstSweep.Task;

        public override Task<int> DeleteFinishedBeforeAsync(
            DateTimeOffset cutoffUtc,
            CancellationToken cancellationToken = default)
        {
            _firstSweep.TrySetResult();
            return Task.FromException<int>(Failure);
        }
    }

    private abstract class StubIntentRepository : IWorkloadUpdateIntentRepository
    {
        public abstract Task<int> DeleteFinishedBeforeAsync(
            DateTimeOffset cutoffUtc,
            CancellationToken cancellationToken = default);

        public Task<WorkloadUpdateIntent?> GetActiveForInstanceAsync(Guid pluginInstanceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Guid?> GetActiveIntentIdAsync(Guid pluginInstanceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkloadUpdateIntent>> GetOpenIntentsAsync(CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<WorkloadUpdateIntent?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<WorkloadUpdateIntent?> GetLatestForInstanceAsync(Guid pluginInstanceId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<WorkloadUpdateIntent>> GetRecentForInstanceAsync(Guid pluginInstanceId, int limit, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task AddAsync(WorkloadUpdateIntent intent, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task UpdateAsync(WorkloadUpdateIntent intent, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class FixedClock(DateTimeOffset now) : IWorkloadClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
