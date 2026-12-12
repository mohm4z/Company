using BB.Application.Jobs;
using BB.Domain.Errors;
using BB.Observability;
using BB.Observability.Errors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Application.Configuration;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Ports;

namespace Workflow.Infrastructure.Workers;

/// <summary>
/// The rounds every pod runs, with no leader. A due timer is claimed with a lease, so of several pods one fires it;
/// the row version of its case decides between a timer and a person who act at the same moment.
/// </summary>
internal sealed class WorkerRounds(IServiceScopeFactory scopes, TimeProvider time, WorkflowOptions options, ILogger<WorkerRounds> logger) : IBackgroundRounds
{
    public const string Timers = "timers";
    public const string Messages = "messages";
    public const string Retention = WorkflowJobs.Retention;
    public const string Distribution = "distribution";
    public const string Absence = "absence";
    public const string Migrations = WorkflowJobs.Migrations;

    /// <summary>How many closed trees one pass deletes; the next pass takes the next ones.</summary>
    private const int RetentionTrees = 200;

    // Resume past holders whose grace period spans multiple bounded worker rounds.
    private int _absenceOffset;
    private int _keptOffset;



    public IReadOnlyList<BackgroundRound> Rounds { get; } =
    [
        new(Timers, options.Workers.TimerPollSeconds, "Fires the timers that are due: timer transitions, task deadlines, escalation entries, job timeouts and job retries."),
        new(Messages, options.Messages.PendingPassSeconds, "Drops the kept messages that expired, and gives the ones kept for a business key to the case that opened for it."),
        new(Distribution, options.Distribution.PassSeconds, "Gives the waiting tasks of push queues to the people who are free, the most urgent first."),
        new(Absence, options.Distribution.AbsenceSeconds, "Returns queued work after its holder's absence grace period."),
        new(Migrations, options.Workers.MigrationPassSeconds, "Moves the cases of the running migration plans to their new version, a batch a pass. One pod at a time."),
        new(Retention, 3600, "Deletes what the Retention settings no longer keep: closed cases with all their rows, technical rows, resolved incidents. One pod at a time."),
    ];

    public async Task<int?> RunAsync(string name, CancellationToken cancellationToken) =>
        (await RunDetailedAsync(name, cancellationToken))?.Handled;

    internal sealed class RoundBudget(TimeProvider clock, int seconds)
    {
        private readonly long _start = clock.GetTimestamp();

        public string Outcome { get; set; } = "Completed";

        public bool Expired()
        {
            if (clock.GetElapsedTime(_start) < TimeSpan.FromSeconds(seconds))
            {
                return false;
            }

            Outcome = "Partial";
            return true;
        }
    }

    public async Task<RoundResult?> RunDetailedAsync(string name, CancellationToken cancellationToken)
    {
        var budget = new RoundBudget(time, options.Workers.RoundBudgetSeconds);
        int? handled = name switch
        {
            Timers => await FireDueTimersAsync(cancellationToken, budget),
            Messages => await OfferKeptMessagesAsync(cancellationToken, budget),
            Retention => await SweepAsync(cancellationToken, budget),
            Distribution => await DistributeAsync(cancellationToken, budget),
            Absence => await ReturnAbsentAsync(cancellationToken, budget),
            Migrations => await MigrateAsync(cancellationToken, budget),
            _ => null,
        };
        return handled.HasValue ? new RoundResult(handled.Value, budget.Outcome) : null;
    }

    /// <summary>Fires the timers that are due, each in its own unit of work. Answers how many it fired.</summary>
    public async Task<int> FireDueTimersAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var workers = options.Workers;
        var now = time.GetUtcNow().UtcDateTime;
        var claim = Guid.NewGuid().ToString("N");
        var claimed = await InScopeAsync(store => store.ClaimDueTimersAsync(claim, now, now.AddSeconds(workers.LeaseSeconds), workers.TimerBatch, cancellationToken));
        var fired = 0;
        foreach (var (timerId, caseId) in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget?.Expired() == true)
            {
                break;
            }
            string? failure = null;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var result = await scope.ServiceProvider.GetRequiredService<TimerService>().FireAsync(caseId, timerId, cancellationToken, claim);
                if (result.IsSuccess)
                {
                    fired++;
                }
                else
                {
                    failure = string.Join(", ", result.Errors.Select(error => error.Code));
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                // Someone changed the case at the same moment: the timer is free again and the next round tries it.
                await InScopeAsync(async store =>
                {
                    await store.ReleaseTimerAsync(timerId, claim, time.GetUtcNow().UtcDateTime, cancellationToken);
                    return true;
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The worker's boundary (ErrorRulesTests.No_catch_all_in_services): logged once with an error id; the
                // timer keeps the code and the id, never the exception's text (Constitution 5.7).
                var errorId = ErrorId.New().Value;
                using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId, [LogFields.ErrorCode] = PlatformErrorCodes.Unexpected.Code }))
                {
                    logger.LogError(exception, "Timer {TimerId} of case {CaseId} failed", timerId, caseId);
                }

                failure = $"{PlatformErrorCodes.Unexpected.Code} (error id {errorId})";
            }

            if (failure is { } error)
            {
                await using var scope = scopes.CreateAsyncScope();
                try
                {
                    await scope.ServiceProvider.GetRequiredService<TimerService>().PostponeAsync(caseId, timerId, claim,
                        TimeSpan.FromSeconds(workers.TimerBackoffSeconds), TimeSpan.FromSeconds(workers.TimerMaxBackoffSeconds),
                        workers.MaxTimerAttempts, error, cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    logger.LogDebug("Timer {TimerId} changed before its failed claim was recorded", timerId);
                }
            }
        }

        return fired;
    }

    /// <summary>
    /// Drops the kept messages that expired, and gives the messages kept for a business key to the case that has
    /// opened for it since. Answers how many keys found their case.
    /// </summary>
    public async Task<int> OfferKeptMessagesAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var keys = await InScopeAsync(async store =>
        {
            var expired = await store.DeleteExpiredMessagesAsync(now, cancellationToken);
            WorkflowMeasurements.ExpiredMessages.Add(expired);
            return await store.KeysWithKeptMessagesAsync(options.Workers.TimerBatch, cancellationToken);
        });
        var adopted = 0;
        foreach (var (definitionKey, scope, businessKey) in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget?.Expired() == true)
            {
                break;
            }
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                if (await unit.ServiceProvider.GetRequiredService<TimerService>().AdoptKeptAsync(definitionKey, scope, businessKey, cancellationToken))
                {
                    adopted++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("The case of {DefinitionKey} {BusinessKey} changed meanwhile; its kept messages wait for the next pass", definitionKey, businessKey);
            }
        }

        var deferred = await InScopeAsync(store => store.DeferredMessagesAsync(options.Workers.TimerBatch, cancellationToken));
        foreach (var copy in deferred)
        {
            if (budget?.Expired() == true) break;
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                if (await scope.ServiceProvider.GetRequiredService<TimerService>().OfferDeferredAsync(copy, cancellationToken)) adopted++;
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Receiver of message {MessageId} changed during delivery", copy.MessageId);
            }
        }

        // A message a case keeps because its condition did not hold is offered when a step is entered. A condition
        // that reads the time or a setting can come true while nothing moves the case: those are offered again here,
        // a page a pass, and the page moves on past the cases that took nothing.
        var offset = Volatile.Read(ref _keptOffset);
        var roots = await InScopeAsync(store => store.RootsWithKeptMessagesAsync(now, offset, options.Workers.TimerBatch, cancellationToken));
        foreach (var root in roots)
        {
            if (budget?.Expired() == true) break;
            await using var unit = scopes.CreateAsyncScope();
            try
            {
                if (await unit.ServiceProvider.GetRequiredService<TimerService>().OfferKeptAsync(root, cancellationToken))
                {
                    adopted++;
                    continue;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case {CaseId} changed while its kept messages were offered", root);
            }

            offset++;
        }

        Volatile.Write(ref _keptOffset, roots.Count < options.Workers.TimerBatch ? 0 : offset);
        return adopted;
    }

    /// <summary>
    /// Gives the tasks of push queues that have nobody to the people who are free now. Each task in its own unit of
    /// work: of two pods that try the same task, the row version of its case lets one through. Answers how many
    /// tasks found their person.
    /// </summary>
    public async Task<int> ReturnAbsentAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var count = 0;
        var offset = Volatile.Read(ref _absenceOffset);
        var size = options.Distribution.BatchPerQueue;
        while (budget?.Expired() != true)
        {
            var page = await InScopeAsync(store => store.AbsentTasksAsync(time.GetUtcNow().UtcDateTime, offset, size, cancellationToken));
            foreach (var row in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (budget?.Expired() == true) return count;
                await using var unit = scopes.CreateAsyncScope();
                try
                {
                    if (await unit.ServiceProvider.GetRequiredService<TaskService>().ReturnAbsentAsync(row.Task, row.Case, row.Holder, cancellationToken))
                    {
                        count++;
                        continue;
                    }
                }
                catch (DbUpdateConcurrencyException)
                {
                    logger.LogDebug("Holder of task {TaskId} changed during absence review", row.Task);
                }
                Volatile.Write(ref _absenceOffset, ++offset);
            }
            if (page.Count < size)
            {
                Volatile.Write(ref _absenceOffset, 0);
                break;
            }
        }
        return count;
    }

    public async Task<int> DistributeAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var waiting = await InScopeAsync(store => store.TasksAwaitingAllocationAsync(options.Distribution.BatchPerQueue, cancellationToken));
        var given = 0;
        foreach (var (taskId, caseId) in waiting)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget?.Expired() == true)
            {
                break;
            }
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                if (await unit.ServiceProvider.GetRequiredService<TaskService>().AllocateAsync(taskId, cancellationToken))
                {
                    given++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case {CaseId} changed meanwhile; task {TaskId} waits for the next distribution round", caseId, taskId);
            }
        }

        return given;
    }

    /// <summary>
    /// Moves a batch of case trees for every running migration plan, each tree in its own unit of work. One pod
    /// does it at a time; a tree that changed meanwhile waits for the next pass. Answers how many trees moved.
    /// </summary>
    public async Task<int> MigrateAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var total = 0;
        await using var scope = scopes.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Migrations,
            TimeSpan.Zero,
            async token =>
            {
                foreach (var planId in await InScopeAsync(store => store.RunningMigrationsAsync(token)))
                {
                    if (budget?.Expired() == true)
                    {
                        break;
                    }

                    total += await MovePlanAsync(planId, token, budget);
                }
            },
            cancellationToken);
        if (outcome != JobLockOutcome.Ran && budget is not null)
        {
            budget.Outcome = "Deferred";
        }

        return total;
    }

    private async Task<int> MovePlanAsync(Guid planId, CancellationToken cancellationToken, RoundBudget? budget)
    {
        var from = await InScopeAsync(async store => (await store.FindMigrationAsync(planId, cancellationToken))?.FromDefinitionId);
        if (from is not { } source)
        {
            return 0;
        }

        var trees = await InScopeAsync(store => store.TreesToMoveAsync(source, planId, options.Workers.MigrationBatch, cancellationToken));
        var (moved, refused) = (0, 0);
        foreach (var root in trees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget?.Expired() == true)
            {
                break;
            }
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                var outcome = await unit.ServiceProvider.GetRequiredService<MigrationService>().MoveTreeAsync(planId, root, cancellationToken);
                moved += outcome == MoveOutcome.Moved ? 1 : 0;
                refused += outcome == MoveOutcome.Refused ? 1 : 0;
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case tree {RootCaseId} changed meanwhile; plan {PlanId} takes it at the next pass", root, planId);
            }
        }

        await using var last = scopes.CreateAsyncScope();
        await last.ServiceProvider.GetRequiredService<MigrationService>().RecordPassAsync(planId, moved, refused, trees.Count == 0, cancellationToken);
        if (moved + refused > 0)
        {
            logger.LogInformation("Migration plan {PlanId}: {Moved} case trees moved, {Refused} refused", planId, moved, refused);
        }

        return moved;
    }

    /// <summary>
    /// Deletes what is no longer kept. One pod does it at a time, and not again within half an hour; a pass takes a
    /// bounded part, so a large backlog goes over several passes. Answers how many rows of cases, technical rows and
    /// incidents went.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken, RoundBudget? budget = null)
    {
        var keep = options.Retention;
        var now = time.GetUtcNow().UtcDateTime;
        var swept = 0;
        await using var scope = scopes.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Retention,
            TimeSpan.FromMinutes(30),
            async token =>
            {
                var result = await scope.ServiceProvider.GetRequiredService<IWorkflowStore>().DeleteExpiredAsync(
                    now.AddDays(-keep.HistoryDays), now.AddDays(-keep.MessagingDays), now.AddDays(-keep.IncidentDays), RetentionTrees, token);
                swept = result.Total;
                if (swept > 0)
                {
                    logger.LogInformation(
                        "Retention deleted {Cases} cases, {Technical} technical rows and {Incidents} incidents", result.Cases, result.TechnicalRows, result.Incidents);
                }
            },
            cancellationToken);
        if (outcome != JobLockOutcome.Ran && budget is not null)
        {
            budget.Outcome = "Deferred";
        }

        logger.LogDebug("Retention round: {Outcome}", outcome);
        return swept;
    }

    private async Task<T> InScopeAsync<T>(Func<IWorkflowStore, Task<T>> body)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await body(scope.ServiceProvider.GetRequiredService<IWorkflowStore>());
    }
}

/// <summary>
/// Starts the rounds on this pod, each as often as it asks. It is one way to start them and holds no logic of its
/// own: with <c>Workflow:Workers:Enabled</c> false the pod starts none, and a scheduler outside the service starts
/// them through the API instead.
/// </summary>
internal sealed class WorkflowWorker(IBackgroundRounds rounds, WorkflowOptions options, TimeProvider time, ILogger<WorkflowWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Workers.Enabled)
        {
            return;
        }

        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, rounds.Rounds.Min(round => round.EverySeconds))), time);
        var due = rounds.Rounds.ToDictionary(round => round.Name, _ => time.GetUtcNow());
        try
        {
            while (await ticks.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var round in rounds.Rounds)
                {
                    if (time.GetUtcNow() < due[round.Name])
                    {
                        continue;
                    }

                    due[round.Name] = time.GetUtcNow().AddSeconds(round.EverySeconds);
                    try
                    {
                        await rounds.RunAsync(round.Name, stoppingToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogError(exception, "Round {Round} of the workflow worker failed; the next one runs as planned", round.Name);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The pod is stopping: a lease that is left runs out by itself.
        }
    }
}
