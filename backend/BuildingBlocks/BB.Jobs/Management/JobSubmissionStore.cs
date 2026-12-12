using System.Data.Common;
using Audit.Contracts.Events;
using BB.Jobs.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Platform.Audit.Client.Recording;

namespace BB.Jobs.Management;

/// <summary>JOB_SUBMISSIONS in the service's own schema (docs/plans/BACKGROUND-JOBS-PLAN.md §8).</summary>
internal interface IJobSubmissionStore
{
    /// <summary>
    /// Commits <paramref name="candidate"/>, or returns the submission that already holds its caller, action and
    /// request key (another request with the same key, now or earlier).
    /// </summary>
    Task<JobSubmission> RecordAsync(JobSubmission candidate, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the submission's row (<c>SELECT … FOR UPDATE NOWAIT</c>) in a transaction of its own, for as long as the
    /// returned handle lives. Null when another transaction (a request or the reconciler of another pod) holds it.
    /// </summary>
    Task<ILockedJobSubmission?> TryLockAsync(Guid submissionId, CancellationToken cancellationToken);

    /// <summary>Ids of the pending submissions created before <paramref name="createdBeforeUtc"/>, oldest first.</summary>
    Task<IReadOnlyList<Guid>> PendingAsync(DateTime createdBeforeUtc, int max, CancellationToken cancellationToken);

    /// <summary>Deletes finished submissions created before <paramref name="createdBeforeUtc"/>. Returns how many.</summary>
    Task<int> PurgeAsync(DateTime createdBeforeUtc, CancellationToken cancellationToken);
}

/// <summary>A submission whose row this process holds locked.</summary>
internal interface ILockedJobSubmission : IAsyncDisposable
{
    JobSubmission Submission { get; }

    Task<JobRun?> FindRunAsync(string runId, CancellationToken cancellationToken);

    /// <summary>JOB_RUNS rows created with <paramref name="operationId"/> (IX_JOB_RUNS_OPERATION).</summary>
    Task<IReadOnlyList<JobRun>> RunsOfOperationAsync(Guid operationId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the submission (accepted or rejected by the caller) and its audit entry in the lock's transaction and
    /// commits: both or neither. The entry's id is the submission's id.
    /// </summary>
    Task CompleteAsync(JobAuditEntry audit, AuditActor actor, CancellationToken cancellationToken);
}

/// <summary><see cref="IJobSubmissionStore"/> on the service's DbContext; every call uses a DbContext of its own.</summary>
internal sealed class EfJobSubmissionStore<TDbContext>(IServiceScopeFactory scopeFactory) : IJobSubmissionStore
    where TDbContext : DbContext
{
    /// <summary>ORA-00054: resource busy and acquire with NOWAIT specified.</summary>
    private const string OracleResourceBusy = "ORA-00054";

    public async Task<JobSubmission> RecordAsync(JobSubmission candidate, CancellationToken cancellationToken)
    {
        // Two rounds: a concurrent insert of the same key makes the first fail, and the second reads its row.
        for (var attempt = 0; ; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
            var existing = await db.Set<JobSubmission>().AsNoTracking().SingleOrDefaultAsync(
                s => s.Caller == candidate.Caller && s.Action == candidate.Action && s.RequestKeyHash == candidate.RequestKeyHash,
                cancellationToken);
            if (existing is not null)
            {
                return existing;
            }

            db.Add(candidate);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return candidate;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // UX_JOB_SUBMISSIONS_KEY: read the other request's row.
            }
        }
    }

    public async Task<ILockedJobSubmission?> TryLockAsync(Guid submissionId, CancellationToken cancellationToken)
    {
        var scope = scopeFactory.CreateAsyncScope();
        IDbContextTransaction? transaction = null;
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
            transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (!await TryLockRowAsync(db, transaction.GetDbTransaction(), submissionId, cancellationToken))
            {
                await transaction.DisposeAsync();
                await scope.DisposeAsync();
                return null;
            }

            var submission = await db.Set<JobSubmission>().SingleAsync(s => s.Id == submissionId, cancellationToken);
            return new Locked(scope, db, transaction, submission);
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }

            await scope.DisposeAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<Guid>> PendingAsync(DateTime createdBeforeUtc, int max, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        return await db.Set<JobSubmission>().AsNoTracking()
            .Where(s => s.State == JobSubmissionState.Pending && s.CreatedAtUtc < createdBeforeUtc)
            .OrderBy(s => s.CreatedAtUtc)
            .Select(s => s.Id)
            .Take(max)
            .ToListAsync(cancellationToken);
    }

    public async Task<int> PurgeAsync(DateTime createdBeforeUtc, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
        return await db.Set<JobSubmission>()
            .Where(s => (s.State == JobSubmissionState.Accepted || s.State == JobSubmissionState.Rejected) && s.CreatedAtUtc < createdBeforeUtc)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static async Task<bool> TryLockRowAsync(TDbContext db, DbTransaction transaction, Guid submissionId, CancellationToken cancellationToken)
    {
        var entity = db.Model.FindEntityType(typeof(JobSubmission))
            ?? throw new InvalidOperationException($"{typeof(TDbContext).Name} has no JOB_SUBMISSIONS: call ApplyJobHistory() in its model.");
        var oracle = db.Database.ProviderName?.Contains("Oracle", StringComparison.OrdinalIgnoreCase) == true;
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entity.GetTableName()!, entity.GetSchema());

        await using var select = db.Database.GetDbConnection().CreateCommand();
        select.Transaction = transaction;
        // The id through the model's own type mapping (a GUID is RAW(16) on Oracle, in the provider's byte order).
        var parameter = entity.FindProperty(nameof(JobSubmission.Id))!.GetRelationalTypeMapping()
            .CreateParameter(select, "submissionId", submissionId, nullable: false);
        select.Parameters.Add(parameter);
        select.CommandText = $"SELECT ID FROM {table} WHERE ID = {(oracle ? ":" : "@")}submissionId" + (oracle ? " FOR UPDATE NOWAIT" : string.Empty);
        try
        {
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException($"There is no job submission {submissionId}.");
            }

            return true;
        }
        catch (DbException ex) when (ex.Message.Contains(OracleResourceBusy, StringComparison.Ordinal))
        {
            return false;
        }
    }

    private sealed class Locked(AsyncServiceScope scope, TDbContext db, IDbContextTransaction transaction, JobSubmission submission) : ILockedJobSubmission
    {
        public JobSubmission Submission => submission;

        public Task<JobRun?> FindRunAsync(string runId, CancellationToken cancellationToken) =>
            db.Set<JobRun>().AsNoTracking().SingleOrDefaultAsync(r => r.RunId == runId, cancellationToken);

        public async Task<IReadOnlyList<JobRun>> RunsOfOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
            await db.Set<JobRun>().AsNoTracking().Where(r => r.OperationId == operationId).OrderBy(r => r.CreatedAtUtc).ToListAsync(cancellationToken);

        public async Task CompleteAsync(JobAuditEntry audit, AuditActor actor, CancellationToken cancellationToken)
        {
            scope.ServiceProvider.GetRequiredService<AuditRecorder>().Record(
                db, audit.EntityType, audit.EntityId, audit.Label, audit.Operation, audit.Changes,
                entryId: submission.Id, actor: actor, correlationId: submission.TraceId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            // Not committed: rolled back, and the row lock goes with it.
            await transaction.DisposeAsync();
            await scope.DisposeAsync();
        }
    }
}
