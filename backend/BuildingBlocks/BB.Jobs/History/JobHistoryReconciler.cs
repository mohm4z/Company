using BB.Jobs.Hosting;
using Hangfire;
using Hangfire.Oracle.Core;
using Hangfire.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.History;

/// <summary>Fault injection for tests around the history write in Hangfire's commit. Null in production.</summary>
internal sealed class JobHistoryHooks
{
    /// <summary>Before the history write, behind its savepoint: a throw is a failed history write.</summary>
    public Action<JobStateChange>? BeforeWrite { get; set; }

    /// <summary>After the history write, outside the savepoint: a throw rolls back Hangfire's whole commit.</summary>
    public Action<JobStateChange>? AfterWrite { get; set; }
}

/// <summary>
/// Repairs the run history from what Hangfire committed (PR 9 review findings 3 and 7, docs/plans/BACKGROUND-JOBS-PLAN.md §7
/// "History and Hangfire"). The history is written in Hangfire's transaction, so the two only part when that write
/// failed and was rolled back to its savepoint: the run id is then in Hangfire's set <see cref="RepairSet"/>, committed
/// with the state. Every <c>Jobs:History:ReconcileInterval</c>, on every worker pod, the runs in that set are repaired
/// and taken out of it in one transaction. The history purge repairs the same way, before anything is deleted, the
/// unfinished runs nobody touched for the retention period.
/// <para>
/// A repair runs as a command of a Hangfire write transaction on the run's job, so it holds the job's row lock: no state
/// change of that job commits meanwhile, and what it reads of Hangfire is final. It is idempotent; pods that repair the
/// same run one after the other change it once.
/// </para>
/// </summary>
internal sealed partial class JobHistoryReconciler(
    JobStorage storage,
    IJobHistoryStore store,
    IOptions<JobsOptions> options,
    TimeProvider time,
    ILogger<JobHistoryReconciler> logger) : BackgroundService
{
    /// <summary>Hangfire set of the runs whose history write failed in a committed transaction.</summary>
    public const string RepairSet = "bb-jobs:history-repair";

    /// <summary>The message of a failed attempt the history learns from Hangfire (the error id is in the worker's log).</summary>
    public const string FailedReason = "The attempt failed. Its error id is in the worker's log; the run history recorded it late.";

    /// <summary>Above any score (Unix seconds); Oracle's NUMBER cannot take <see cref="double.MaxValue"/>.</summary>
    private const double MaxScore = 1e15;

    /// <summary>Score of a repair entry: when it was added (oldest repaired first).</summary>
    public static double Score(TimeProvider time) => time.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>One round: repairs up to <c>Jobs:History:ReconcileBatchSize</c> runs of <see cref="RepairSet"/>. Returns how many it repaired.</summary>
    public int Reconcile()
    {
        List<string> runIds;
        using (var connection = storage.GetConnection())
        {
            runIds = connection is JobStorageConnection storageConnection
                ? storageConnection.GetFirstByLowestScoreFromSet(RepairSet, 0, MaxScore, options.Value.History.ReconcileBatchSize)
                : [.. connection.GetAllItemsFromSet(RepairSet).Take(options.Value.History.ReconcileBatchSize)];
        }

        var repaired = 0;
        foreach (var runId in runIds)
        {
            try
            {
                if (Repair(runId, fromRepairSet: true) != JobRunRepair.Unchanged)
                {
                    repaired++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RepairFailed(logger, ex, runId);
            }
        }

        return repaired;
    }

    /// <summary>
    /// Brings one run in line with Hangfire (and, <paramref name="fromRepairSet"/>, takes it out of <see cref="RepairSet"/>
    /// in the same transaction).
    /// </summary>
    public JobRunRepair Repair(string runId, bool fromRepairSet = false)
    {
        var result = JobRunRepair.Unchanged;
        if (storage is OracleStorage && long.TryParse(runId, out _) && store.SharesHangfireDatabase)
        {
            using var connection = storage.GetConnection();
            using var transaction = (OracleWriteOnlyTransaction)connection.CreateWriteTransaction();
            transaction.AddCommand(runId, "BB.Jobs run history repair", commit =>
            {
                // The job's row is locked by this commit: what Hangfire committed for it cannot change meanwhile.
                var (lookup, committed) = CommittedJob.Read(storage, runId);
                result = store.Repair(runId, lookup, committed, commit.Connection, commit.Transaction);
            });
            if (fromRepairSet)
            {
                transaction.RemoveFromSet(RepairSet, runId);
            }

            transaction.Commit();
        }
        else
        {
            var (lookup, committed) = CommittedJob.Read(storage, runId);
            result = store.Repair(runId, lookup, committed, null, null);
            if (fromRepairSet)
            {
                using var connection = storage.GetConnection();
                using var transaction = connection.CreateWriteTransaction();
                transaction.RemoveFromSet(RepairSet, runId);
                transaction.Commit();
            }
        }

        if (result != JobRunRepair.Unchanged)
        {
            Repaired(logger, runId, result);
        }

        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.Value.History.ReconcileInterval, time, stoppingToken);
                var repaired = Reconcile();
                if (repaired > 0)
                {
                    RoundDone(logger, repaired);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Oracle down: the entries stay in Hangfire's set for the next round.
                RoundFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Run {RunId}: history {Result} from the job engine's committed state")]
    private static partial void Repaired(ILogger logger, string runId, JobRunRepair result);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Repaired the history of {Count} job runs")]
    private static partial void RoundDone(ILogger logger, int count);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not repair the history of job run {RunId}; trying again next round")]
    private static partial void RepairFailed(ILogger logger, Exception exception, string runId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The job history reconciler could not run this round; trying again next round")]
    private static partial void RoundFailed(ILogger logger, Exception exception);
}
