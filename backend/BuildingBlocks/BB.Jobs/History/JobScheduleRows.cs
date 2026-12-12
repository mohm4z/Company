using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace BB.Jobs.History;

/// <summary>
/// The lock that serializes every change of a recurring definition's schedule across pods (PR 9 review finding 6): its
/// JOB_SCHEDULES row, taken with <c>SELECT … FOR UPDATE WAIT</c> in the caller's transaction. The registrar's sync (at
/// start and every <c>Jobs:Server:ScheduleSyncInterval</c>) and an operator's pause or resume both read the paused flag
/// under it and change Hangfire's recurring job before they commit, so a stale read can never be applied after a newer
/// decision.
/// </summary>
internal static class JobScheduleRows
{
    /// <summary>How long a sync or a pause waits for the row (the holder only changes one Hangfire recurring job).</summary>
    public const int LockWaitSeconds = 30;

    /// <summary>
    /// Locks the definition's row in <paramref name="db"/>'s current transaction and returns it, tracked and read under
    /// the lock. A definition without a row gets an unpaused one (the insert holds the row until the commit; a concurrent
    /// insert of the same id waits for it and then finds it).
    /// </summary>
    public static async Task<JobSchedule> LockAsync(DbContext db, string definitionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("The JOB_SCHEDULES row lock needs a transaction.");
        for (var attempt = 0; ; attempt++)
        {
            if (await TryLockAsync(db, transaction.GetDbTransaction(), definitionId, cancellationToken))
            {
                var tracked = db.Set<JobSchedule>().Local.FirstOrDefault(s => s.DefinitionId == definitionId);
                if (tracked is not null)
                {
                    // Read under the lock, not an earlier copy.
                    await db.Entry(tracked).ReloadAsync(cancellationToken);
                    return tracked;
                }

                return await db.Set<JobSchedule>().SingleAsync(s => s.DefinitionId == definitionId, cancellationToken);
            }

            var created = new JobSchedule(definitionId, paused: false, changedBy: null, nowUtc);
            db.Add(created);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return created;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // PK_JOB_SCHEDULES: another pod inserted it meanwhile; lock that row.
                db.Entry(created).State = EntityState.Detached;
            }
        }
    }

    /// <returns>False when the definition has no row yet.</returns>
    private static async Task<bool> TryLockAsync(DbContext db, DbTransaction transaction, string definitionId, CancellationToken cancellationToken)
    {
        var entity = db.Model.FindEntityType(typeof(JobSchedule))
            ?? throw new InvalidOperationException($"{db.GetType().Name} has no JOB_SCHEDULES: call ApplyJobHistory() in its model.");
        var oracle = db.Database.ProviderName?.Contains("Oracle", StringComparison.OrdinalIgnoreCase) == true;
        var sql = db.GetService<ISqlGenerationHelper>();
        var table = sql.DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());
        var property = entity.FindProperty(nameof(JobSchedule.DefinitionId))!;
        var column = sql.DelimitIdentifier(property.GetColumnName());

        await using var select = db.Database.GetDbConnection().CreateCommand();
        select.Transaction = transaction;
        select.Parameters.Add(property.GetRelationalTypeMapping().CreateParameter(select, "definitionId", definitionId, nullable: false));
        select.CommandText = $"SELECT {column} FROM {table} WHERE {column} = {(oracle ? ":" : "@")}definitionId"
            + (oracle ? $" FOR UPDATE WAIT {LockWaitSeconds}" : string.Empty);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken);
    }
}
