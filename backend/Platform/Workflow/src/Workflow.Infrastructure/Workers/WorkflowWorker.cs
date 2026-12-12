using BB.Application.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Application.Configuration;
using Workflow.Application.Features;
using Workflow.Application.Observability;
using Workflow.Application.Ports;

namespace Workflow.Infrastructure.Workers;

/// <summary>
/// The rounds every pod runs, with no leader. A due timer is claimed with a lease, so of several pods one fires it;
/// the row version of its case decides between a timer and a person who act at the same moment.
/// </summary>
internal sealed class WorkerRounds(IServiceScopeFactory scopes, TimeProvider time, WorkflowOptions options, WorkflowMetrics metrics, ILogger<WorkerRounds> logger) : IBackgroundRounds
{
    public const string Timers = "timers";
    public const string Messages = "messages";
    public const string Retention = WorkflowJobs.Retention;
    public const string Distribution = "distribution";
    public const string Migrations = WorkflowJobs.Migrations;

    /// <summary>How many closed trees one pass deletes; the next pass takes the next ones.</summary>
    private const int RetentionTrees = 200;

    /// <summary>About how many rows of each kind one pass of the retention round deletes.</summary>
    private const int RetentionRows = 5000;

    private readonly string _owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    public IReadOnlyList<BackgroundRound> Rounds { get; } =
    [
        new(Timers, options.Workers.TimerPollSeconds, "Fires the timers that are due: timer transitions, task deadlines, escalation entries, job timeouts and job retries."),
        new(Messages, options.Messages.PendingPassSeconds, "Drops the kept messages that expired, and gives the ones kept for a business key to the case that opened for it."),
        new(Distribution, options.Distribution.PassSeconds, "Gives the waiting tasks of push queues to the people who are free, the most urgent first."),
        new(Migrations, options.Workers.MigrationPassSeconds, "Moves the cases of the running migration plans to their new version, a batch a pass. One pod at a time."),
        new(Retention, 3600, "Deletes what the Retention settings no longer keep: closed cases with all their rows, technical rows, resolved incidents. One pod at a time."),
    ];

    public async Task<RoundOutcome?> RunAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var outcome = name switch
            {
                Timers => await TimersRoundAsync(cancellationToken),
                Messages => await MessagesRoundAsync(cancellationToken),
                Retention => await RetentionRoundAsync(cancellationToken),
                Distribution => await DistributionRoundAsync(cancellationToken),
                Migrations => await MigrationsRoundAsync(cancellationToken),
                _ => null,
            };
            if (outcome is not null)
            {
                metrics.Round(name, outcome.Result.ToString().ToLowerInvariant());
            }

            return outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Whoever started the round hears of it; the measure says that this pod has a round that fails.
            metrics.Round(name, "failed");
            throw;
        }
    }

    /// <summary>Fires the timers that are due. Answers how many it fired.</summary>
    public async Task<int> FireDueTimersAsync(CancellationToken cancellationToken) => (await TimersRoundAsync(cancellationToken)).Handled;

    /// <summary>The round of the kept messages. Answers how many keys found their case and how many trees took a message.</summary>
    public async Task<int> OfferKeptMessagesAsync(CancellationToken cancellationToken) => (await MessagesRoundAsync(cancellationToken)).Handled;

    /// <summary>The distribution round. Answers how many tasks found their person.</summary>
    public async Task<int> DistributeAsync(CancellationToken cancellationToken) => (await DistributionRoundAsync(cancellationToken)).Handled;

    /// <summary>The round of the migration plans. Answers how many trees moved.</summary>
    public async Task<int> MigrateAsync(CancellationToken cancellationToken) => (await MigrationsRoundAsync(cancellationToken)).Handled;

    /// <summary>
    /// When a round that begins now stops taking new items (<c>Workflow:Workers:RoundBudgetSeconds</c>). A round asks
    /// between two items: an item is never cut short, so a round ends at most one item after its budget.
    /// </summary>
    private DateTimeOffset Budget() => time.GetUtcNow().AddSeconds(options.Workers.RoundBudgetSeconds);

    private bool Spent(DateTimeOffset budget) => time.GetUtcNow() >= budget;

    private static RoundOutcome Ended(int handled, int left) =>
        new(left == 0 ? RoundResult.Completed : RoundResult.Partial, handled, left);

    /// <summary>
    /// Fires the timers that are due, each in its own unit of work. What the round claimed and did not reach, because
    /// its budget ran out or the pod is stopping, is free again at once.
    /// </summary>
    private async Task<RoundOutcome> TimersRoundAsync(CancellationToken cancellationToken)
    {
        var workers = options.Workers;
        var budget = Budget();
        var now = time.GetUtcNow().UtcDateTime;
        // One claim for this round only: a round that ran past its lease, of this pod or another, never passes for
        // the round that took the timer after it. Fire, release, postpone and give up are all asked with the claim.
        var claim = $"{_owner}:{Guid.NewGuid():N}";
        var claimed = await InScopeAsync(store => store.ClaimDueTimersAsync(claim, now, now.AddSeconds(workers.LeaseSeconds), workers.TimerBatch, cancellationToken));
        var fired = 0;
        var reached = 0;
        try
        {
            for (; reached < claimed.Count && !Spent(budget); reached++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (timerId, caseId) = claimed[reached];
                string? failure = null;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var result = await scope.ServiceProvider.GetRequiredService<TimerService>().FireAsync(caseId, timerId, claim, cancellationToken);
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
                        await store.ReleaseTimerAsync(timerId, claim, cancellationToken);
                        return true;
                    });
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Timer {TimerId} of case {CaseId} failed", timerId, caseId);
                    failure = exception.Message;
                }

                if (failure is { } error)
                {
                    var outcome = await InScopeAsync(store => store.PostponeTimerAsync(
                        timerId,
                        claim,
                        time.GetUtcNow().UtcDateTime,
                        TimeSpan.FromSeconds(workers.TimerBackoffSeconds),
                        TimeSpan.FromSeconds(workers.TimerMaxBackoffSeconds),
                        workers.MaxTimerAttempts,
                        error,
                        cancellationToken));
                    if (outcome == TimerPostponement.LastAttempt)
                    {
                        await GiveUpAsync(caseId, timerId, claim, error, cancellationToken);
                    }
                }
            }
        }
        finally
        {
            if (reached < claimed.Count)
            {
                await ReleaseAsync([.. claimed.Skip(reached).Select(timer => timer.TimerId)], claim);
            }
        }

        return Ended(fired, claimed.Count - reached);
    }

    /// <summary>
    /// Frees the timers a round claimed and did not reach, so that the next round takes them now and not after the
    /// lease. It has a few seconds of its own, because the pod may be stopping; a release that does not go through
    /// costs only the wait for the lease.
    /// </summary>
    private async Task ReleaseAsync(IReadOnlyList<Guid> timers, string claim)
    {
        try
        {
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IWorkflowStore>();
            foreach (var timer in timers)
            {
                await store.ReleaseTimerAsync(timer, claim, grace.Token);
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("{Count} claimed timers were not released in time; they are free when their lease ends", timers.Count);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "{Count} claimed timers were not released; they are free when their lease ends", timers.Count);
        }
    }

    // Where the pending pass stands among the trees that hold kept messages: a page each pass, then from the start.
    private int _keptPage;

    // Where the last distribution pass stopped in each queue (definition key, queue code).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string DefinitionKey, string QueueCode), int> _waitingBehind = new();

    // The queue a distribution pass begins with: the one the last pass stopped at when its budget ran out.
    private int _firstQueue;

    /// <summary>
    /// Drops the kept messages that expired, gives the messages kept for a business key to the case that has opened
    /// for it since, and offers the messages a tree keeps to its cases again — a page of trees each pass, every tree
    /// in its turn. Handled: how many keys found their case and how many trees took a message.
    /// </summary>
    private async Task<RoundOutcome> MessagesRoundAsync(CancellationToken cancellationToken)
    {
        var budget = Budget();
        var now = time.GetUtcNow().UtcDateTime;
        var keys = await InScopeAsync(async store =>
        {
            metrics.Expired(await store.DeleteExpiredMessagesAsync(now, cancellationToken));
            return await store.KeysWithKeptMessagesAsync(options.Workers.TimerBatch, cancellationToken);
        });
        var adopted = 0;
        var reached = 0;
        for (; reached < keys.Count && !Spent(budget); reached++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (definitionKey, scope, businessKey) = keys[reached];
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

        if (reached < keys.Count)
        {
            // Out of budget before the trees: the next pass takes the page of trees this one owes.
            return Ended(adopted, keys.Count - reached);
        }

        var page = options.Workers.TimerBatch;
        var skip = _keptPage;
        var trees = await InScopeAsync(store => store.TreesWithKeptMessagesAsync(now, skip, page, cancellationToken));
        var looked = 0;
        for (; looked < trees.Count && !Spent(budget); looked++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tree = trees[looked];
            try
            {
                await using var unit = scopes.CreateAsyncScope();
                if (await unit.ServiceProvider.GetRequiredService<TimerService>().OfferKeptAsync(tree, cancellationToken))
                {
                    adopted++;
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Case {CaseId} changed meanwhile; its kept messages wait for the next pass", tree);
            }
        }

        _keptPage = looked == trees.Count && trees.Count < page ? 0 : skip + looked;
        return Ended(adopted, trees.Count - looked);
    }

    /// <summary>
    /// Gives the tasks of push queues that have nobody to the people who are free now. Each task in its own unit of
    /// work: of two pods that try the same task, the row version of its case lets one through. Handled: how many
    /// tasks found their person.
    /// </summary>
    private async Task<RoundOutcome> DistributionRoundAsync(CancellationToken cancellationToken)
    {
        var budget = Budget();
        var batch = options.Distribution.BatchPerQueue;
        var queues = await InScopeAsync(store => store.QueuesAwaitingAllocationAsync(cancellationToken));
        foreach (var emptied in _waitingBehind.Keys.Except(queues).ToList())
        {
            _waitingBehind.TryRemove(emptied, out _);
        }

        var given = 0;
        var untried = 0;
        // A pass that ran out of budget begins the next one with the queue it stopped at: no queue is always the last.
        var first = queues.Count == 0 ? 0 : _firstQueue % queues.Count;
        var visited = 0;
        for (; visited < queues.Count && !Spent(budget); visited++)
        {
            // Every queue has its own share of the pass: one whose tasks find nobody takes no turn from another.
            var queue = queues[(first + visited) % queues.Count];
            var behind = _waitingBehind.GetValueOrDefault(queue);
            var waiting = await InScopeAsync(store => store.TasksAwaitingAllocationAsync(queue.DefinitionKey, queue.QueueCode, behind, batch, cancellationToken));
            if (waiting.Count == 0 && behind > 0)
            {
                // The end of the queue: the pass begins at its head again.
                behind = 0;
                waiting = await InScopeAsync(store => store.TasksAwaitingAllocationAsync(queue.DefinitionKey, queue.QueueCode, 0, batch, cancellationToken));
            }

            var left = 0;
            var tried = 0;
            for (; tried < waiting.Count && !Spent(budget); tried++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (taskId, caseId) = waiting[tried];
                try
                {
                    await using var unit = scopes.CreateAsyncScope();
                    if (await unit.ServiceProvider.GetRequiredService<TaskService>().AllocateAsync(taskId, cancellationToken))
                    {
                        given++;
                    }
                    else
                    {
                        left++;
                    }
                }
                catch (DbUpdateConcurrencyException)
                {
                    left++;
                    logger.LogDebug("Case {CaseId} changed meanwhile; task {TaskId} waits for the next distribution round", caseId, taskId);
                }
            }

            // What found nobody stays at the head of its queue: the next pass looks behind it, so a task further back
            // that someone can take is reached, and after the end the pass begins at the head again.
            _waitingBehind[queue] = tried == waiting.Count && waiting.Count < batch ? 0 : behind + left;
            if (tried < waiting.Count)
            {
                untried += waiting.Count - tried;
                break;
            }
        }

        var unvisited = queues.Count - visited;
        _firstQueue = unvisited == 0 ? 0 : first + visited;
        return new RoundOutcome(unvisited == 0 ? RoundResult.Completed : RoundResult.Partial, given, untried);
    }

    /// <summary>
    /// Moves a batch of case trees for every running migration plan, each tree in its own unit of work. One pod
    /// does it at a time; a tree that changed meanwhile waits for the next pass. Handled: how many trees moved.
    /// </summary>
    private async Task<RoundOutcome> MigrationsRoundAsync(CancellationToken cancellationToken)
    {
        var budget = Budget();
        var (total, left) = (0, 0);
        await using var scope = scopes.CreateAsyncScope();
        var ran = await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Migrations,
            TimeSpan.Zero,
            async token =>
            {
                var plans = await InScopeAsync(store => store.RunningMigrationsAsync(token));
                var reached = 0;
                for (; reached < plans.Count && !Spent(budget); reached++)
                {
                    var (moved, waiting) = await MovePlanAsync(plans[reached], budget, token);
                    total += moved;
                    left += waiting;
                }

                left += plans.Count - reached;
            },
            cancellationToken);
        return ran == JobLockOutcome.Ran ? Ended(total, left) : new RoundOutcome(RoundResult.Deferred, 0);
    }

    private async Task<(int Moved, int Left)> MovePlanAsync(Guid planId, DateTimeOffset budget, CancellationToken cancellationToken)
    {
        var from = await InScopeAsync(async store => (await store.FindMigrationAsync(planId, cancellationToken))?.FromDefinitionId);
        if (from is not { } source)
        {
            return (0, 0);
        }

        var trees = await InScopeAsync(store => store.TreesToMoveAsync(source, planId, options.Workers.MigrationBatch, cancellationToken));
        var (moved, refused) = (0, 0);
        var reached = 0;
        for (; reached < trees.Count && !Spent(budget); reached++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = trees[reached];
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

        return (moved, trees.Count - reached);
    }

    /// <summary>
    /// Deletes what is no longer kept. One pod does it at a time, and not again within half an hour; a pass takes a
    /// bounded part, so a large backlog goes over several passes. Handled: how many rows of cases, technical rows
    /// and incidents went. Deferred when another pod runs it now or ran it within that half hour.
    /// </summary>
    private async Task<RoundOutcome> RetentionRoundAsync(CancellationToken cancellationToken)
    {
        var keep = options.Retention;
        var now = time.GetUtcNow().UtcDateTime;
        var budget = Budget();
        var swept = 0;
        var more = false;
        await using var scope = scopes.CreateAsyncScope();
        var outcome = await scope.ServiceProvider.GetRequiredService<IJobLock>().RunAsync(
            WorkflowJobs.Retention,
            TimeSpan.FromMinutes(30),
            async token =>
            {
                // Pass after pass, each one bounded, until nothing is left or the time of the round is spent.
                var store = scope.ServiceProvider.GetRequiredService<IWorkflowStore>();
                do
                {
                    var result = await store.DeleteExpiredAsync(
                        now.AddDays(-keep.HistoryDays), now.AddDays(-keep.MessagingDays), now.AddDays(-keep.IncidentDays), RetentionTrees, RetentionRows, token);
                    swept += result.Total;
                    more = result.More;
                    if (result.Total > 0)
                    {
                        logger.LogInformation(
                            "Retention deleted {Cases} cases, {CaseRows} rows of closed cases, {Technical} technical rows and {Incidents} incidents",
                            result.Cases,
                            result.CaseRows,
                            result.TechnicalRows,
                            result.Incidents);
                    }
                }
                while (more && !Spent(budget));
            },
            cancellationToken);
        logger.LogDebug("Retention round: {Outcome}", outcome);

        // What is left is not counted: 1 says that the next run finds more.
        return outcome == JobLockOutcome.Ran ? Ended(swept, more ? 1 : 0) : new RoundOutcome(RoundResult.Deferred, swept);
    }

    /// <summary>
    /// A timer that failed too many times stops being tried; an incident on its case says so. The two are one save:
    /// when it does not go through, the timer is still pending, and the round that claims it next gives it up again.
    /// </summary>
    private async Task GiveUpAsync(Guid caseId, Guid timerId, string claim, string error, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<TimerService>().GiveUpAsync(caseId, timerId, claim, error, cancellationToken);
            if (result.IsFailure)
            {
                logger.LogError("Timer {TimerId} of case {CaseId} could not be given up ({Codes}); a later round tries again", timerId, caseId, string.Join(", ", result.Errors.Select(problem => problem.Code)));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Timer {TimerId} of case {CaseId} could not be given up; a later round tries again", timerId, caseId);
        }
    }

    private async Task<T> InScopeAsync<T>(Func<IWorkflowStore, Task<T>> body)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await body(scope.ServiceProvider.GetRequiredService<IWorkflowStore>());
    }
}

/// <summary>
/// Starts the rounds on this pod, each as often as it asks and each on its own: a round that is slow keeps no other
/// round waiting. It is one way to start them and holds no logic of its own: with <c>Workflow:Workers:Enabled</c>
/// false the pod starts none, and a scheduler outside the service starts them through the API instead.
/// </summary>
internal sealed class WorkflowWorker(IBackgroundRounds rounds, WorkflowOptions options, TimeProvider time, ILogger<WorkflowWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.Workers.Enabled
            ? Task.WhenAll(rounds.Rounds.Select(round => RunEveryAsync(round, stoppingToken)))
            : Task.CompletedTask;

    private async Task RunEveryAsync(BackgroundRound round, CancellationToken stoppingToken)
    {
        // The host goes on starting: the first round begins when it has.
        await Task.Yield();
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, round.EverySeconds)), time);
        try
        {
            do
            {
                try
                {
                    var outcome = await rounds.RunAsync(round.Name, stoppingToken);
                    if (outcome is { Result: RoundResult.Partial })
                    {
                        logger.LogWarning(
                            "Round {Round} ran out of its budget: {Handled} handled, {Left} left for the next one", round.Name, outcome.Handled, outcome.Left);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Round {Round} of the workflow worker failed; the next one runs as planned", round.Name);
                }
            }
            while (await ticks.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The pod is stopping: the round released what it had not reached.
        }
    }
}
