using System.Data;
using Integration.Infrastructure.Persistence;
using Integration.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Oracle.ManagedDataAccess.Client;

namespace Integration.Infrastructure.Inbound;

/// <summary>
/// One pass of the inbound pump (docs/plans/INTEGRATION-PLAN.md §9 step 5, §15): in one transaction it locks up to
/// <see cref="IntegrationInboundOptions.BatchSize"/> <c>Received</c> messages, oldest first, with <c>FOR UPDATE SKIP LOCKED</c>
/// (rows another pod holds are skipped, never waited for), maps each and saves the states together with the outbox rows
/// of their events, then commits. Mapping is local work of the connector (no vendor call), so the locks are short; a pod
/// that dies mid-pass rolls back and the messages stay <c>Received</c> for any pod.
/// </summary>
internal sealed class InboundBatch(IntegrationDbContext db, InboundMapper mapper)
{
    private const string Due = $"""
        SELECT m.RECEIPT_ID
          FROM {IntegrationDbContext.Schema}.{InboundMessageConfiguration.Table} m
         WHERE m.STATE = 'Received'
         ORDER BY m.RECEIVED_AT_UTC
           FOR UPDATE SKIP LOCKED
        """;

    /// <returns>How many messages this pass took.</returns>
    public async Task<int> RunAsync(int max, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var ids = new List<Guid>(max);
        await using (var select = new OracleCommand(Due, (OracleConnection)db.Database.GetDbConnection())
        {
            Transaction = (OracleTransaction)transaction.GetDbTransaction(),
            BindByName = true,
        })
        {
            // SKIP LOCKED locks rows as they are fetched: read only as many as this pass takes.
            select.FetchSize = 16 * 1024;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (ids.Count < max && await reader.ReadAsync(cancellationToken))
            {
                ids.Add(new Guid((byte[])reader.GetValue(0)));
            }
        }

        if (ids.Count == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return 0;
        }

        var messages = await db.InboundMessages.Where(m => ids.Contains(m.Id)).ToListAsync(cancellationToken);
        foreach (var message in messages.OrderBy(m => m.ReceivedAtUtc))
        {
            await mapper.MapAsync(message, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ids.Count;
    }
}

/// <summary>The worker's inbound pump: a pass every <see cref="IntegrationInboundOptions.PollInterval"/>, at once again while passes are full.</summary>
internal sealed partial class InboundPump(IServiceScopeFactory scopes, IntegrationInboundOptions options, ILogger<InboundPump> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var taken = 0;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                taken = await scope.ServiceProvider.GetRequiredService<InboundBatch>().RunAsync(Math.Max(1, options.BatchSize), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                PassFailed(logger, exception);
            }

            if (taken < options.BatchSize)
            {
                try
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    [LoggerMessage(EventId = 64, Level = LogLevel.Warning, Message = "An inbound pump pass failed; its messages stay Received and are tried again")]
    private static partial void PassFailed(ILogger logger, Exception exception);
}
