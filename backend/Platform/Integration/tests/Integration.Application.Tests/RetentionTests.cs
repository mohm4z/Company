using BB.Application.Messaging;
using Integration.Application.Abstractions;
using Integration.Application.Features.Maintenance;
using Integration.Domain.Errors;

namespace Integration.Application.Tests;

/// <summary>
/// Phase I9 (docs/plans/INTEGRATION-PLAN.md §10 "Retention"): the purge use cases behind Integration.Worker's jobs, on a fixed
/// clock: the cutoff, the batch loop (until a short batch), the order of the steps, progress after every batch, and
/// validation before any delete.
/// </summary>
public sealed class RetentionTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 3, 0, 0, DateTimeKind.Utc);

    private readonly Store _store = new();
    private readonly List<RetentionProgress> _progress = [];

    private Task Report(RetentionProgress progress, CancellationToken cancellationToken)
    {
        _progress.Add(progress);
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Calls_are_deleted_batch_by_batch_from_30_days_back_until_a_short_batch()
    {
        _store.Calls = 2500;

        var result = await new PurgeCallsCommandHandler(_store, new Clock()).Handle(new PurgeCallsCommand(), Report, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(Now.AddDays(-30), result.Value.CutoffUtc);
        Assert.Equal(2500, result.Value.Deleted["calls"]);
        Assert.Equal([1000, 1000, 500], _store.Batches);
        Assert.All(_store.Cutoffs, cutoff => Assert.Equal(Now.AddDays(-30), cutoff));
        Assert.Equal([(1000L, false), (2000L, false), (2500L, true)], _progress.Select(p => (p.Deleted, p.StepFinished)));
    }

    [Fact]
    public async Task History_purges_async_requests_then_inbound_messages_from_90_days_back()
    {
        _store.Requests = 700;
        _store.Inbound = 200;

        var result = await new PurgeHistoryCommandHandler(_store, new Clock()).Handle(new PurgeHistoryCommand(), Report, default);

        Assert.Equal(Now.AddDays(-90), result.Value.CutoffUtc);
        Assert.Equal(["async-requests", "inbound-messages"], result.Value.Deleted.Keys);
        Assert.Equal((700L, 200L, 900L), (result.Value.Deleted["async-requests"], result.Value.Deleted["inbound-messages"], result.Value.Total));
        Assert.Equal(["async-requests", "async-requests", "inbound-messages"], _progress.Select(p => p.Step));
        Assert.Equal([500, 200, 200], _store.Batches);
    }

    [Fact]
    public async Task Messages_use_the_shared_purge_from_7_days_back()
    {
        var purge = new Messages();

        var result = await new PurgeMessagesCommandHandler(purge, new Clock()).Handle(new PurgeMessagesCommand(BatchSize: 10), null, default);

        Assert.Equal((Now.AddDays(-7), 3L, 0L), (result.Value.CutoffUtc, result.Value.Deleted["outbox"], result.Value.Deleted["inbox"]));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(3651, 10)]
    [InlineData(30, 0)]
    [InlineData(30, 10_001)]
    public async Task Out_of_range_input_is_refused_before_anything_is_deleted(int days, int batch)
    {
        var calls = await new PurgeCallsCommandHandler(_store, new Clock()).Handle(new PurgeCallsCommand(days, batch), Report, default);
        var history = await new PurgeHistoryCommandHandler(_store, new Clock()).Handle(new PurgeHistoryCommand(days, batch), Report, default);

        Assert.True(calls.IsFailure);
        Assert.Contains(calls.Errors[0].Code, new[] { IntegrationErrorCodes.PurgeCalls.OlderThanDays.OutOfRange.Code, IntegrationErrorCodes.PurgeCalls.BatchSize.OutOfRange.Code });
        Assert.True(history.IsFailure);
        Assert.Contains(history.Errors[0].Code, new[] { IntegrationErrorCodes.PurgeHistory.OlderThanDays.OutOfRange.Code, IntegrationErrorCodes.PurgeHistory.BatchSize.OutOfRange.Code });
        Assert.Empty(_store.Batches);
    }

    [Fact]
    public async Task A_cancelled_run_stops_between_batches()
    {
        _store.Calls = 5000;
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PurgeCallsCommandHandler(_store, new Clock()).Handle(
            new PurgeCallsCommand(), (_, _) =>
            {
                cancel.Cancel();
                return Task.CompletedTask;
            },
            cancel.Token));

        Assert.Equal([1000], _store.Batches);
    }

    private sealed class Clock : IClock
    {
        public DateTime UtcNow => Now;
    }

    private sealed class Store : IIntegrationRetention
    {
        public int Calls { get; set; }

        public int Requests { get; set; }

        public int Inbound { get; set; }

        public List<int> Batches { get; } = [];

        public List<DateTime> Cutoffs { get; } = [];

        public Task<int> DeleteCallsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            var n = Take(Calls, beforeUtc, batchSize);
            Calls -= n;
            return Task.FromResult(n);
        }

        public Task<int> DeleteFinishedAsyncRequestsAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            var n = Take(Requests, beforeUtc, batchSize);
            Requests -= n;
            return Task.FromResult(n);
        }

        public Task<int> DeleteHandledInboundMessagesAsync(DateTime beforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            var n = Take(Inbound, beforeUtc, batchSize);
            Inbound -= n;
            return Task.FromResult(n);
        }

        private int Take(int left, DateTime cutoff, int batchSize)
        {
            var n = Math.Min(left, batchSize);
            Batches.Add(n);
            Cutoffs.Add(cutoff);
            return n;
        }
    }

    private sealed class Messages : IMessagePurge
    {
        private int _outbox = 3;

        public Task<int> DeleteProcessedOutboxAsync(DateTime processedBeforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            var n = Math.Min(_outbox, batchSize);
            _outbox -= n;
            return Task.FromResult(n);
        }

        public Task<int> DeleteHandledInboxAsync(DateTime handledBeforeUtc, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
