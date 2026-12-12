using BB.Application.Messaging;
using BB.Domain;
using Inventory.Application.Abstractions;
using Inventory.Application.Features.Maintenance.Commands.PurgeMessages;

namespace Inventory.Application.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md D17, J8: Inventory's messaging purge (the same use case as Sales', on the shared
/// port) deletes published outbox rows and old inbox rows in batches, outbox first, until a batch comes back short,
/// reports progress after every batch, and validates its input.
/// </summary>
public sealed class PurgeMessagesCommandHandlerTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Deletes_outbox_then_inbox_in_batches_until_a_batch_is_short()
    {
        var purge = new FakePurge(outboxRows: 2500, inboxRows: 1000);
        var progress = new List<PurgeMessagesProgress>();

        var result = await Handler(purge).Handle(new PurgeMessagesCommand(7, 1000), Record(progress), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new PurgeMessagesResult(Now.AddDays(-7), 2500, 1000), result.Value);
        // Outbox: 1000, 1000, 500 (short: done). Inbox: 1000 (full), 0 (short: done).
        Assert.Equal(["outbox 1000", "outbox 1000", "outbox 1000", "inbox 1000", "inbox 1000"], purge.Calls);
        Assert.Equal(
            [
                new PurgeMessagesProgress("outbox", 1000, false),
                new PurgeMessagesProgress("outbox", 2000, false),
                new PurgeMessagesProgress("outbox", 2500, true),
                new PurgeMessagesProgress("inbox", 1000, false),
                new PurgeMessagesProgress("inbox", 1000, true),
            ],
            progress);
    }

    [Fact]
    public async Task The_cutoff_is_now_minus_the_days_for_both_tables()
    {
        var purge = new FakePurge(outboxRows: 0, inboxRows: 0);

        var result = await Handler(purge).Handle(new PurgeMessagesCommand(30, 50), onProgress: null, CancellationToken.None);

        Assert.Equal(Now.AddDays(-30), result.Value.CutoffUtc);
        Assert.Equal([Now.AddDays(-30), Now.AddDays(-30)], purge.Cutoffs);
        Assert.Equal(["outbox 50", "inbox 50"], purge.Calls);
    }

    [Theory]
    [InlineData(0, 1000, "OlderThanDays")]
    [InlineData(3651, 1000, "OlderThanDays")]
    [InlineData(7, 0, "BatchSize")]
    [InlineData(7, 10_001, "BatchSize")]
    public async Task Out_of_range_input_is_rejected_without_deleting_anything(int days, int batchSize, string field)
    {
        var purge = new FakePurge(outboxRows: 10, inboxRows: 10);

        var result = await Handler(purge).Handle(new PurgeMessagesCommand(days, batchSize), onProgress: null, CancellationToken.None);

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorType.Validation, error.Type);
        Assert.Equal(field, error.Field);
        Assert.Empty(purge.Calls);
    }

    [Fact]
    public void The_validator_accepts_the_defaults_and_the_limits()
    {
        Assert.True(PurgeMessagesCommandValidator.Validate(new PurgeMessagesCommand()).IsSuccess);
        Assert.True(PurgeMessagesCommandValidator.Validate(new PurgeMessagesCommand(1, 1)).IsSuccess);
        Assert.True(PurgeMessagesCommandValidator.Validate(new PurgeMessagesCommand(3650, 10_000)).IsSuccess);
        Assert.Equal(2, PurgeMessagesCommandValidator.Validate(new PurgeMessagesCommand(0, 0)).Errors.Count);
        Assert.Equal((7, 1000), (new PurgeMessagesCommand().OlderThanDays, new PurgeMessagesCommand().BatchSize));
    }

    [Fact]
    public async Task A_cancelled_run_stops_between_batches()
    {
        using var cancel = new CancellationTokenSource();
        var purge = new FakePurge(outboxRows: 5000, inboxRows: 5000);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler(purge).Handle(
            new PurgeMessagesCommand(7, 1000),
            (p, _) =>
            {
                if (p.Deleted == 2000)
                {
                    cancel.Cancel();
                }

                return Task.CompletedTask;
            },
            cancel.Token));

        Assert.Equal(["outbox 1000", "outbox 1000"], purge.Calls);
    }

    private static PurgeMessagesCommandHandler Handler(FakePurge purge) => new(purge, new FixedClock());

    private static Func<PurgeMessagesProgress, CancellationToken, Task> Record(List<PurgeMessagesProgress> progress) => (p, _) =>
    {
        progress.Add(p);
        return Task.CompletedTask;
    };

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }

    private sealed class FakePurge(int outboxRows, int inboxRows) : IMessagePurge
    {
        private int _outbox = outboxRows;
        private int _inbox = inboxRows;

        public List<string> Calls { get; } = [];

        public List<DateTime> Cutoffs { get; } = [];

        public Task<int> DeleteProcessedOutboxAsync(DateTime processedBeforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            Calls.Add($"outbox {batchSize}");
            Cutoffs.Add(processedBeforeUtc);
            var deleted = Math.Min(batchSize, _outbox);
            _outbox -= deleted;
            return Task.FromResult(deleted);
        }

        public Task<int> DeleteHandledInboxAsync(DateTime handledBeforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            Calls.Add($"inbox {batchSize}");
            Cutoffs.Add(handledBeforeUtc);
            var deleted = Math.Min(batchSize, _inbox);
            _inbox -= deleted;
            return Task.FromResult(deleted);
        }
    }
}
