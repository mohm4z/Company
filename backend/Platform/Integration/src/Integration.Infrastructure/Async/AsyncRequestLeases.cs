using System.Data;
using Integration.Infrastructure.Persistence;
using Integration.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Integration.Infrastructure.Async;

/// <summary>
/// Hands due async requests to one worker pod (docs/plans/INTEGRATION-PLAN.md §8 step 3, §15). In one short transaction it locks
/// due rows with <c>FOR UPDATE SKIP LOCKED</c> (rows another pod is leasing at that moment are skipped, never waited for),
/// stamps each with a new lease token and an end time, and commits. A row is due when it is <c>Pending</c>,
/// <c>WaitingRetry</c> or <c>Paused</c>, its next attempt time has come and no live lease holds it, and (for ordered
/// operations) no earlier request with the same ordering key, operation and caller is still unfinished.
/// </summary>
internal sealed class AsyncRequestLeases(IntegrationDbContext db, TimeProvider time)
{
    private const string Due = $"""
        SELECT r.REQUEST_ID
          FROM {IntegrationDbContext.Schema}.{AsyncRequestConfiguration.Table} r
         WHERE r.STATE IN ('Pending', 'WaitingRetry', 'Paused')
           AND r.NEXT_ATTEMPT_AT_UTC <= :now
           AND (r.LEASE_UNTIL_UTC IS NULL OR r.LEASE_UNTIL_UTC < :now)
           AND (r.ORDERED = FALSE OR r.ORDERING_KEY IS NULL OR NOT EXISTS (
                SELECT 1
                  FROM {IntegrationDbContext.Schema}.{AsyncRequestConfiguration.Table} e
                 WHERE e.ORDERING_KEY = r.ORDERING_KEY
                   AND e.OPERATION_ID = r.OPERATION_ID
                   AND e.CALLER = r.CALLER
                   AND e.SEQ < r.SEQ
                   AND e.STATE IN ('Pending', 'WaitingRetry', 'Paused')))
         ORDER BY r.SEQ
           FOR UPDATE OF r.REQUEST_ID SKIP LOCKED
        """;

    private const string Stamp = $"""
        UPDATE {IntegrationDbContext.Schema}.{AsyncRequestConfiguration.Table}
           SET LEASE_TOKEN = :token, LEASE_UNTIL_UTC = :until
         WHERE REQUEST_ID = :id
        """;

    /// <returns>The leased request ids with their lease tokens, oldest first; at most <paramref name="max"/>.</returns>
    public async Task<IReadOnlyList<(Guid RequestId, Guid Token)>> LeaseDueAsync(int max, TimeSpan lease, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var leased = new List<(Guid, Guid)>();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var connection = (OracleConnection)db.Database.GetDbConnection();
        var oracleTransaction = (OracleTransaction)transaction.GetDbTransaction();

        var ids = new List<Guid>(max);
        await using (var select = new OracleCommand(Due, connection) { Transaction = oracleTransaction, BindByName = true })
        {
            select.Parameters.Add(new OracleParameter("now", OracleDbType.TimeStamp) { Value = now });
            // SKIP LOCKED locks rows as they are fetched: read only as many as this pass takes.
            select.FetchSize = 16 * 1024;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (ids.Count < max && await reader.ReadAsync(cancellationToken))
            {
                ids.Add(new Guid((byte[])reader.GetValue(0)));
            }
        }

        foreach (var id in ids)
        {
            var token = Guid.NewGuid();
            await using var stamp = new OracleCommand(Stamp, connection) { Transaction = oracleTransaction, BindByName = true };
            stamp.Parameters.Add(new OracleParameter("token", OracleDbType.Raw) { Value = token.ToByteArray() });
            stamp.Parameters.Add(new OracleParameter("until", OracleDbType.TimeStamp) { Value = now + lease });
            stamp.Parameters.Add(new OracleParameter("id", OracleDbType.Raw) { Value = id.ToByteArray() });
            await stamp.ExecuteNonQueryAsync(cancellationToken);
            leased.Add((id, token));
        }

        await transaction.CommitAsync(cancellationToken);
        return leased;
    }
}
