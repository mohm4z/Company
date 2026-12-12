using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using BB.Observability;
using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Scheduling;

/// <summary>Hangfire's recurring jobs of the worker's schema, as the registrar needs them.</summary>
internal interface IRecurringJobStore
{
    IReadOnlyCollection<string> ListIds();

    void AddOrUpdate(JobDefinition definition);

    void Remove(string recurringJobId);
}

/// <summary><see cref="IRecurringJobStore"/> on Hangfire's <c>recurring-jobs</c> set and <see cref="IRecurringJobManager"/>.</summary>
internal sealed class HangfireRecurringJobStore(JobStorage storage, IRecurringJobManager manager) : IRecurringJobStore
{
    /// <summary>Hangfire's set of recurring job ids.</summary>
    private const string RecurringJobsSet = "recurring-jobs";

    public IReadOnlyCollection<string> ListIds()
    {
        using var connection = storage.GetConnection();
        return connection.GetAllItemsFromSet(RecurringJobsSet);
    }

    public void AddOrUpdate(JobDefinition definition) =>
        manager.AddOrUpdate(
            definition.Id,
            DispatcherJob.Create(definition.Id, "{}", definition.Queue),
            definition.Cron!,
            new RecurringJobOptions { TimeZone = JobDefinitionRegistry.TimeZoneOf(definition) });

    public void Remove(string recurringJobId) => manager.RemoveIfExists(recurringJobId);
}

/// <summary>
/// Brings Hangfire's recurring jobs in line with the definitions and JOB_SCHEDULES right now (what every replica does at
/// start and every <c>Jobs:Server:ScheduleSyncInterval</c>). Each definition is applied under its JOB_SCHEDULES row lock
/// with the paused flag read under it, the same lock the management API's pause and resume hold while they change the
/// flag and Hangfire, so pods never apply a stale decision (PR 9 review finding 6).
/// </summary>
public interface IRecurringJobSync
{
    Task SyncAsync(CancellationToken cancellationToken);
}

/// <summary>What one registration did.</summary>
/// <param name="Registered">Recurring definitions added to (or kept in) Hangfire.</param>
/// <param name="Removed">Hangfire recurring jobs removed: paused definitions and ids no definition has any more.</param>
/// <param name="MissingLocks">Definitions without a JOB_LOCK row: their runs fail until a migration adds it.</param>
internal sealed record RecurringJobSync(IReadOnlyList<string> Registered, IReadOnlyList<string> Removed, IReadOnlyList<string> MissingLocks);

/// <summary>Fault injection for tests: called with the definition's row locked, before Hangfire is changed. Null in production.</summary>
internal sealed class RecurringJobSyncHooks
{
    /// <summary>The definition and the paused flag read under its lock.</summary>
    public Func<string, bool, Task>? BeforeApply { get; set; }
}

/// <summary>
/// Registers the recurring definitions in Hangfire (docs/plans/BACKGROUND-JOBS-PLAN.md §5 <c>Scheduling/</c>, D10): for every
/// recurring definition, under its JOB_SCHEDULES row lock (<see cref="IJobScheduleStore.SyncAsync"/>), <c>AddOrUpdate</c>
/// when it is not paused and <c>RemoveIfExists</c> when it is; <c>RemoveIfExists</c> for recurring jobs whose id no
/// definition has any more (a removed definition, or one that is no longer recurring). Every replica does it at start
/// (while Oracle is unreachable it tries again every <c>Jobs:Server:RegistrationRetryDelay</c>) and then every
/// <c>Jobs:Server:ScheduleSyncInterval</c>, so a pause or resume whose Hangfire change was interrupted (a pod that died
/// between Hangfire and its commit) still ends as the stored decision says. It is idempotent.
/// </summary>
internal sealed partial class RecurringJobRegistrar(
    JobDefinitionRegistry registry,
    IRecurringJobStore recurringJobs,
    IJobScheduleStore schedules,
    RecurringJobSyncHooks hooks,
    IOptions<JobsOptions> options,
    TimeProvider time,
    ILogger<RecurringJobRegistrar> logger) : BackgroundService, IRecurringJobSync
{
    internal const string JobName = "jobs-recurring-registration";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            using (var run = BackgroundRun.Start(logger, JobName))
            {
                try
                {
                    await SyncAsync(stoppingToken, atStart: !started);
                    started = true;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    var retry = started ? options.Value.Server.ScheduleSyncInterval : options.Value.Server.RegistrationRetryDelay;
                    run.Fail(ex, $"it is tried again in {retry.TotalSeconds:0} s");
                }
            }

            try
            {
                await Task.Delay(started ? options.Value.Server.ScheduleSyncInterval : options.Value.Server.RegistrationRetryDelay, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    Task IRecurringJobSync.SyncAsync(CancellationToken cancellationToken) => SyncAsync(cancellationToken);

    /// <summary>Brings Hangfire's recurring jobs in line with the definitions and JOB_SCHEDULES.</summary>
    /// <param name="atStart">Log every definition (the pod's first sync); later rounds log changes only.</param>
    internal async Task<RecurringJobSync> SyncAsync(CancellationToken cancellationToken, bool atStart = false)
    {
        var before = recurringJobs.ListIds().ToHashSet(StringComparer.Ordinal);
        var registered = new List<string>();
        var removed = new List<string>();

        foreach (var definition in registry.Recurring.OrderBy(d => d.Id, StringComparer.Ordinal))
        {
            var paused = await schedules.SyncAsync(
                definition.Id,
                async isPaused =>
                {
                    if (hooks.BeforeApply is { } beforeApply)
                    {
                        await beforeApply(definition.Id, isPaused);
                    }

                    Apply(definition, isPaused);
                },
                cancellationToken);

            if (paused)
            {
                if (before.Contains(definition.Id))
                {
                    removed.Add(definition.Id);
                    Removed(logger, definition.Id, "it is paused");
                }
                else if (atStart)
                {
                    // Paused and already absent from Hangfire: nothing to do, but say so once at start.
                    Removed(logger, definition.Id, "it is paused");
                }
            }
            else
            {
                registered.Add(definition.Id);
                if (atStart || !before.Contains(definition.Id))
                {
                    Registered(logger, definition.Id, definition.Cron!, definition.TimeZone ?? "UTC");
                }
            }
        }

        var recurringIds = registry.Recurring.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in recurringJobs.ListIds().Where(id => !recurringIds.Contains(id)).Order(StringComparer.Ordinal))
        {
            recurringJobs.Remove(id);
            removed.Add(id);
            Removed(logger, id, "no recurring definition has this id");
        }

        var lockNames = registry.Definitions.Where(d => !d.AllowConcurrent).Select(d => d.Id).ToList();
        var missingLocks = await schedules.FindMissingLocksAsync(lockNames, cancellationToken);
        if (missingLocks.Count > 0)
        {
            LocksMissing(logger, string.Join(", ", missingLocks));
        }

        return new RecurringJobSync(registered, [.. removed.Order(StringComparer.Ordinal)], missingLocks);
    }

    /// <summary>
    /// Puts one definition in Hangfire as <paramref name="paused"/> says. Called with its JOB_SCHEDULES row locked (by
    /// the sync, or by the management API's pause and resume).
    /// </summary>
    internal void Apply(JobDefinition definition, bool paused)
    {
        if (paused)
        {
            recurringJobs.Remove(definition.Id);
        }
        else
        {
            recurringJobs.AddOrUpdate(definition);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Recurring job {DefinitionId} registered: {Cron} ({TimeZone})")]
    private static partial void Registered(ILogger logger, string definitionId, string cron, string timeZone);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Recurring job {DefinitionId} is not scheduled: {Why}")]
    private static partial void Removed(ILogger logger, string definitionId, string why);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "JOB_LOCK has no row for {DefinitionIds}: their runs fail until a migration adds them (PlatformJobs.LockNames)")]
    private static partial void LocksMissing(ILogger logger, string definitionIds);
}
