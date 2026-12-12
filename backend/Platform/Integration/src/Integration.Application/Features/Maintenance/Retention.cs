using BB.Domain;

namespace Integration.Application.Features.Maintenance;

/// <summary>Ranges every purge command shares (docs/plans/INTEGRATION-PLAN.md §10 "Retention", phase I9).</summary>
public static class RetentionLimits
{
    public const int MinOlderThanDays = 1;
    public const int MaxOlderThanDays = 3650;
    public const int MinBatchSize = 1;
    public const int MaxBatchSize = 10_000;
    public const int DefaultBatchSize = 1000;

    /// <summary>
    /// Both values within their ranges; the errors are the purge's own codes (<c>Purge&lt;What&gt;.OlderThanDays.OutOfRange</c>,
    /// <c>….BatchSize.OutOfRange</c>) with the range as <c>min</c> / <c>max</c>.
    /// </summary>
    public static Result Validate(ErrorCode olderThanDaysOutOfRange, ErrorCode batchSizeOutOfRange, int olderThanDays, int batchSize)
    {
        ArgumentNullException.ThrowIfNull(olderThanDaysOutOfRange);
        ArgumentNullException.ThrowIfNull(batchSizeOutOfRange);
        List<Error> errors = [];
        if (olderThanDays is < MinOlderThanDays or > MaxOlderThanDays)
        {
            errors.Add(olderThanDaysOutOfRange.ToError(("min", MinOlderThanDays), ("max", MaxOlderThanDays)));
        }

        if (batchSize is < MinBatchSize or > MaxBatchSize)
        {
            errors.Add(batchSizeOutOfRange.ToError(("min", MinBatchSize), ("max", MaxBatchSize)));
        }

        return errors.Count == 0 ? Result.Success() : Result.Failure([.. errors]);
    }
}

/// <summary>Progress after a batch: the step, the rows deleted in it so far, and whether the step is done.</summary>
public sealed record RetentionProgress(string Step, long Deleted, bool StepFinished);

/// <summary>What one purge deleted, per step (in the order the steps ran).</summary>
/// <param name="CutoffUtc">Rows older than this were deleted.</param>
public sealed record RetentionResult(DateTime CutoffUtc, IReadOnlyDictionary<string, long> Deleted)
{
    public long Total => Deleted.Values.Sum();
}

/// <summary>
/// Runs one delete step batch by batch until a batch comes back short. Every batch is its own commit, so a run stopped
/// between batches (cancellation) or a crash loses nothing and the next run carries on where this one stopped.
/// </summary>
public static class BatchPurge
{
    public static async Task<long> RunAsync(
        string step,
        Func<DateTime, int, CancellationToken, Task<int>> deleteBatch,
        DateTime cutoffUtc,
        int batchSize,
        Func<RetentionProgress, CancellationToken, Task>? onProgress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deleteBatch);
        long deleted = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await deleteBatch(cutoffUtc, batchSize, cancellationToken);
            deleted += batch;
            var finished = batch < batchSize;
            if (onProgress is not null)
            {
                await onProgress(new RetentionProgress(step, deleted, finished), cancellationToken);
            }

            if (finished)
            {
                return deleted;
            }
        }
    }
}
