namespace Inventory.Application.Features.Maintenance.Commands.PurgeMessages;

/// <summary>
/// Command: delete the messaging rows Inventory no longer needs (docs/plans/BACKGROUND-JOBS-PLAN.md D17): OUTBOX_MESSAGES rows
/// the broker acknowledged more than <paramref name="OlderThanDays"/> days ago, and INBOX_MESSAGES rows (ids of handled
/// Kafka messages) handled more than <paramref name="OlderThanDays"/> days ago, <paramref name="BatchSize"/> rows per
/// batch and commit. Unpublished outbox rows are never deleted. Run by the <c>inventory.messaging.purge</c> job.
/// Inventory consumes no Kafka topic today, so it has no INBOX_MESSAGES table and the inbox step deletes nothing
/// (the shared <c>IMessagePurge</c> returns 0); it starts working when a consumer adds the table.
/// </summary>
/// <param name="OlderThanDays">
/// Age in days (<see cref="MinOlderThanDays"/>–<see cref="MaxOlderThanDays"/>). An inbox row younger than the Kafka
/// retention still protects against a redelivery; keep this at or above the topics' retention (7 days by default).
/// </param>
/// <param name="BatchSize">Rows per DELETE (<see cref="MinBatchSize"/>–<see cref="MaxBatchSize"/>).</param>
public sealed record PurgeMessagesCommand(int OlderThanDays = PurgeMessagesCommand.DefaultOlderThanDays, int BatchSize = PurgeMessagesCommand.DefaultBatchSize)
{
    public const int DefaultOlderThanDays = 7;
    public const int MinOlderThanDays = 1;
    public const int MaxOlderThanDays = 3650;

    public const int DefaultBatchSize = 1000;
    public const int MinBatchSize = 1;
    public const int MaxBatchSize = 10_000;
}

/// <summary>What one purge deleted.</summary>
/// <param name="CutoffUtc">Rows processed or handled before this were deleted.</param>
public sealed record PurgeMessagesResult(DateTime CutoffUtc, long OutboxDeleted, long InboxDeleted);

/// <summary>
/// Progress after a batch: the step (<see cref="PurgeMessagesProgress.OutboxStep"/> or
/// <see cref="PurgeMessagesProgress.InboxStep"/>), the rows deleted in that step so far, and whether the step is done.
/// </summary>
public sealed record PurgeMessagesProgress(string Step, long Deleted, bool StepFinished)
{
    public const string OutboxStep = "outbox";
    public const string InboxStep = "inbox";
}
