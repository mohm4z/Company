using BB.Domain;
using BB.Application.Paging;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;
using Workflow.Domain.Cases;
using Workflow.Domain.Rules;

namespace Workflow.Application.Features;

/// <summary>What a person does with tasks: list, open, claim, release, complete.</summary>
public sealed class TaskService(IWorkflowStore store, CaseRunner runner, DefinitionCache definitions)
{
    /// <summary>The distribution round gives a waiting task of a push queue to the next free person; false when nobody is.</summary>
    public async Task<bool> AllocateAsync(Guid taskId, CancellationToken cancellationToken)
    {
        if (await store.CaseIdOfTaskAsync(taskId, cancellationToken) is not { } caseId)
        {
            return false;
        }

        var result = await runner.RunAsync(caseId, null, null, (context, work) => CaseEngine.Allocate(context, work, taskId), cancellationToken);
        return result.IsSuccess && result.Value.Work.Tasks.Any(task => task.Id == taskId && task.Assignee is not null);
    }

    public Task<bool> ReturnAbsentAsync(Guid taskId, Guid caseId, Guid expectedHolder, CancellationToken cancellationToken) =>
        store.WithPersonLockAsync(expectedHolder, async () =>
        {
            var changed = false;
            var result = await runner.RunAsync(caseId, null, null, (context, work) =>
                CaseEngine.ReturnAbsent(context, work, taskId, expectedHolder, out changed), cancellationToken);
            return result.IsSuccess && changed;
        }, cancellationToken);

    /// <summary>For who administers tasks: the open tasks, of every definition, of one, or of one of its queues.</summary>
    public async Task<IReadOnlyList<TaskDto>> OpenAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken) =>
        [.. (await store.ListOpenTasksAsync(definitionKey, queueCode, Math.Clamp(take, 1, 200), cancellationToken)).Select(task => TaskDto.Of(task))];

    public async Task<Result<CursorPage<TaskDto>>> OpenPageAsync(string? definitionKey, string? queue, string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "tasks.administer";
        if (!WorkCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListOpenTasksAsync(definitionKey, queue, size + 1, cancellationToken, after);
        return WorkCursor.Page(rows.Select(t => TaskDto.Of(t)).ToList(), size, view, t => new WorkCursor(t.CreatedAtUtc, t.Id, t.Priority));
    }

    /// <summary>The queues of the published definitions, with what waits in each and what is held.</summary>
    public async Task<IReadOnlyList<QueueDto>> QueuesAsync(Guid subject, string? scope, CancellationToken cancellationToken)
    {
        var actor = await runner.ActorAsync(subject, cancellationToken);
        var administrator = actor.Permissions.Contains("Workflow.Tasks.Administer");
        var counts = (await store.QueueCountsAsync(cancellationToken)).ToDictionary(row => (row.DefinitionKey, row.Scope, row.QueueCode), row => (row.Ready, row.Held));
        var live = (await store.ListDefinitionsAsync(cancellationToken)).Where(d => d.Status == DefinitionStatus.Published)
            .ToDictionary(d => (d.Key, d.Scope));
        var scopes = scope is null
            ? live.Keys.Concat(counts.Keys.Select(k => (Key: k.DefinitionKey, k.Scope)))
            : live.Keys.Where(k => k.Scope == "*" || k.Scope == scope).Select(k => (k.Key, Scope: scope));
        var result = new List<QueueDto>();
        foreach (var key in scopes.Distinct().OrderBy(k => k.Key, StringComparer.Ordinal).ThenBy(k => k.Scope, StringComparer.Ordinal))
        {
            if (!live.TryGetValue(key, out var definition) && !live.TryGetValue((key.Key, "*"), out definition)) continue;
            foreach (var queue in definitions.Compile(definition).Document.Queues.OrEmpty())
            {
                var audience = queue.Audience;
                if (!administrator && !audience.GroupKeys(definition.Owner, key.Scope).Any(actor.Groups.Contains)
                    && !(audience.Permission is { } permission && actor.Permissions.Contains(permission))
                    && !audience.Users.OrEmpty().OfType<LiteralUser>().Any(user => user.Subject == subject.ToString("D"))) continue;
                var (ready, held) = counts.GetValueOrDefault((key.Key, key.Scope, queue.Code));
                result.Add(new QueueDto(key.Key, key.Scope, queue.Code, queue.Name.En, queue.Name.Ar,
                    queue.EffectiveDistribution.ToString(), queue.CapacityPerPerson, ready, held));
            }
        }
        return result;
    }

    public async Task<Result<CursorPage<QueueDto>>> QueuesPageAsync(Guid subject, string? scope, string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "queues";
        if (!CatalogCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var visible = await QueuesAsync(subject, scope, cancellationToken);
        var rows = visible.OrderBy(q => q.DefinitionKey, StringComparer.Ordinal).ThenBy(q => q.Scope, StringComparer.Ordinal)
            .ThenBy(q => q.Code, StringComparer.Ordinal).Where(q => after == null || string.CompareOrdinal(q.DefinitionKey, after.First) > 0
                || (q.DefinitionKey == after.First && (string.CompareOrdinal(q.Scope, after.Second) > 0
                    || (q.Scope == after.Second && string.CompareOrdinal(q.Code, after.Third) > 0)))).Take(size + 1).ToList();
        return CatalogCursor.Page(rows, size, q => new(view, q.DefinitionKey, q.Scope, q.Code));
    }

    public async Task<IReadOnlyList<TaskDto>> ListAsync(TaskView view, Guid subject, int take, CancellationToken cancellationToken)
    {
        var actor = await runner.ActorAsync(subject, cancellationToken);
        var rows = await store.ListTasksAsync(view, actor, Math.Clamp(take, 1, 200), cancellationToken);
        return await DescribeTasksAsync(rows, actor, cancellationToken);
    }

    public async Task<Result<CursorPage<TaskDto>>> PageAsync(TaskView view, Guid subject, string? cursor, int size, CancellationToken cancellationToken)
    {
        var list = view == TaskView.Mine ? "tasks.mine" : "tasks.available";
        if (!WorkCursor.TryRead(cursor, list, size, out var after)) return WorkCursor.Invalid;
        var actor = await runner.ActorAsync(subject, cancellationToken);
        var rows = await store.ListTasksAsync(view, actor, size + 1, cancellationToken, after);
        var page = WorkCursor.Page(rows, size, list, t => new WorkCursor(t.CreatedAt, t.Id, t.Priority));
        return new CursorPage<TaskDto>(await DescribeTasksAsync(page.Items, actor, cancellationToken), page.NextCursor, null);
    }

    private async Task<IReadOnlyList<TaskDto>> DescribeTasksAsync(IReadOnlyList<WorkTask> rows, Actor actor, CancellationToken cancellationToken)
    {
        var visible = new Dictionary<Guid, TaskDto>();
        foreach (var group in rows.GroupBy(row => row.CaseId))
        {
            if (await runner.LoadAsync(group.Key, null, actor, cancellationToken) is not { } loaded) continue;
            foreach (var row in group)
            {
                var task = loaded.Work.Tasks.FirstOrDefault(t => t.Id == row.Id);
                if (task is not null && CaseService.MayWork(task, actor))
                    visible[task.Id] = DescribeTask(loaded.Context, loaded.Work, task, actor);
            }
        }
        return [.. rows.Where(t => visible.ContainsKey(t.Id)).Select(t => visible[t.Id])];
    }

    internal static TaskDto DescribeTask(EngineContext context, CaseWork work, WorkTask task, Actor? actor)
    {
        var actions = actor is not null && CaseService.MayWork(task, actor)
            ? CaseEngine.Offered(context, work, actor, onTask: true).Select(ActionDto.Of).ToArray() : [];
        return TaskDto.Of(task, actions) with
        {
            BusinessKey = work.Case.BusinessKey,
            CaseTitleEn = context.Definition.Document.Name.En,
            CaseTitleAr = context.Definition.Document.Name.Ar,
            Decisions = CaseService.Decisions(context, work, actor, task),
        };
    }

    /// <summary>A task with the actions the caller may take on it now.</summary>
    public async Task<Result<TaskDto>> GetAsync(Guid taskId, Guid subject, CancellationToken cancellationToken)
    {
        var actor = await runner.ActorAsync(subject, cancellationToken);
        if (await store.CaseIdOfTaskAsync(taskId, cancellationToken) is not { } caseId
            || await runner.LoadAsync(caseId, null, actor, cancellationToken) is not { } found)
        {
            return WorkflowErrors.Task.NotFound;
        }

        var task = found.Work.Tasks.FirstOrDefault(candidate => candidate.Id == taskId)
            ?? (await store.TasksOfCaseAsync(caseId, cancellationToken)).FirstOrDefault(candidate => candidate.Id == taskId);
        // A task is read by who holds it, may take it or did it, and by who may read its case.
        if (task is null
            || !(actor.Permissions.Contains(CaseService.ReadAllPermission)
                || task.Assignee == actor.Id
                || task.CompletedBy == actor.Id
                || CaseEngine.MayRead(found.Context, found.Work, actor)
                || await store.CompletedWorkInTreeAsync(found.Work.Case.RootCaseId, actor.Id, cancellationToken)))
        {
            return WorkflowErrors.Task.NotFound;
        }

        return DescribeTask(found.Context, found.Work, task, actor);
    }

    public Task<Result<TaskDto>> ClaimAsync(Guid taskId, Guid subject, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null) =>
        RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Claim(context, work, taskId, actor), cancellationToken, expected);

    public Task<Result<TaskDto>> ReleaseAsync(Guid taskId, Guid subject, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null) =>
        RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Release(context, work, taskId, actor), cancellationToken, expected);

    public Task<Result<TaskDto>> CompleteAsync(Guid taskId, Guid subject, ActionInput input, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!CaseRunner.TryReadMap(input.InputsJson, out var inputs))
        {
            return Task.FromResult<Result<TaskDto>>(WorkflowErrors.Action.InputsInvalid);
        }

        var action = new ManualAction(input.Transition, inputs, input.Comment, input.Reason);
        return RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Complete(context, work, taskId, actor, action), cancellationToken, expected, inputs.Values);
    }

    /// <summary>The holder hands the task to another person, who holds it from then on.</summary>
    public async Task<Result<TaskDto>> DelegateAsync(Guid taskId, Guid subject, Guid to, string? comment, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        if (await store.FindPersonAsync(to, cancellationToken) is not { Active: true })
        {
            return WorkflowErrors.Task.NotCandidate;
        }

        var recipient = await runner.RecipientAsync(to, cancellationToken);
        return await RunAsync(taskId, subject, (context, work, actor) =>
            CaseEngine.Delegate(context, work, taskId, actor, to, comment, recipient), cancellationToken, expected);
    }

    /// <summary>An administrator gives the task to a person, or back to its candidates when no person is named.</summary>
    public async Task<Result<TaskDto>> ReassignAsync(Guid taskId, Guid administrator, Guid? to, string? reason, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        // The person who gets the task is read with their groups: the engine asks whether the step has an action for them.
        var recipient = to is { } person ? await runner.RecipientAsync(person, cancellationToken) : null;
        return await RunAsync(taskId, administrator, (context, work, actor) =>
            CaseEngine.Reassign(context, work, taskId, actor, to, reason, recipient), cancellationToken, expected);
    }

    private async Task<Result<TaskDto>> RunAsync(
        Guid taskId, Guid subject, Func<EngineContext, CaseWork, Actor, Result> command, CancellationToken cancellationToken,
        ExpectedWorkflowVersion? expected = null, IEnumerable<DataValue>? named = null)
    {
        if (await store.CaseIdOfTaskAsync(taskId, cancellationToken) is not { } caseId)
        {
            return WorkflowErrors.Task.NotFound;
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var result = await runner.RunAsync(
            caseId, null, actor, (context, work) => command(context, work, actor), cancellationToken, expected: expected, taskId: taskId, named: named);
        if (result.IsFailure)
        {
            return Result.Failure<TaskDto>([.. result.Errors]);
        }

        var (done, engine) = result.Value;
        var task = done.Tasks.First(candidate => candidate.Id == taskId);
        return DescribeTask(engine, done, task, actor);
    }
}

/// <summary>The answers of client systems to the jobs the engine gave them.</summary>
public sealed class JobService(IWorkflowStore store, CaseRunner runner, WorkflowOptions options)
{
    public const int MaxActivation = 100;
    public const int MaxLeaseSeconds = 3600;

    public Task<Result> CompleteAsync(Guid jobId, string? resultJson, string? client, CancellationToken cancellationToken) =>
        CompleteAsync(jobId, resultJson, null, client, cancellationToken);

    /// <summary>The result of a job, from whichever attempt. With a lease token, only the worker that holds the lease is heard.</summary>
    public async Task<Result> CompleteAsync(Guid jobId, string? resultJson, Guid? leaseToken, string? client, CancellationToken cancellationToken)
    {
        // What a job answers is kept with the job, parked with an incident and carried in its events: it is held to
        // the limit of the case data at the door, whether or not a transition reads it into the case.
        DataValue? result = DataValue.Null;
        if (!string.IsNullOrWhiteSpace(resultJson)
            && (System.Text.Encoding.UTF8.GetByteCount(resultJson) > options.Engine.MaxDataBytes || !DataValue.TryParse(resultJson, out result)))
        {
            return Result.Failure(WorkflowErrors.Job.ResultInvalid);
        }

        return await RunAsync(jobId, client, (context, work) => CaseEngine.CompleteJob(context, work, jobId, result, leaseToken), cancellationToken,
            new ParkedFact(ParkedFact.CompletedJob, jobId, result.ToJson()), [result]);
    }

    public Task<Result> FailAsync(Guid jobId, string errorCode, string? message, string? client, CancellationToken cancellationToken) =>
        FailAsync(jobId, new JobFailure(errorCode, message), client, cancellationToken);

    /// <summary>An attempt failed: a transition takes the failure, another attempt is planned, or the job stops as an incident.</summary>
    public Task<Result> FailAsync(Guid jobId, JobFailure failure, string? client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return RunAsync(
            jobId,
            client,
            (context, work) => CaseEngine.FailJob(context, work, jobId, failure.ErrorCode, failure.Message, failure.Retry, failure.Attempt, failure.LeaseToken),
            cancellationToken, new ParkedFact(ParkedFact.FailedJob, jobId, failure.Message, failure.ErrorCode, failure.Retry));
    }

    /// <summary>
    /// A worker takes jobs of the types it serves, each for a while. A lease that runs out frees the job for another
    /// worker; the job keeps its attempt number.
    /// </summary>
    public async Task<Result<JobBatchDto>> ActivateAsync(IReadOnlyList<string>? types, int? max, int? leaseSeconds, string? worker, CancellationToken cancellationToken)
    {
        var wanted = (types ?? []).Where(type => !string.IsNullOrWhiteSpace(type)).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return WorkflowErrors.Action.InputsInvalid with { Field = "types" };
        }

        var now = runner.Now;
        var until = now.AddSeconds(Math.Clamp(leaseSeconds ?? options.Jobs.DefaultLeaseSeconds, 1, MaxLeaseSeconds));
        var left = Math.Clamp(max ?? 10, 1, MaxActivation);
        var owner = string.IsNullOrWhiteSpace(worker) ? "worker" : worker.Length > 200 ? worker[..200] : worker;
        var taken = new List<JobDto>();
        foreach (var type in wanted)
        {
            if (left == 0)
            {
                break;
            }

            var jobs = await store.ActivateJobsAsync(type, owner, now, until, left, cancellationToken);
            taken.AddRange(jobs.Select(JobDto.Of));
            left -= jobs.Count;
        }

        return new JobBatchDto(taken);
    }

    /// <summary>The worker that holds the lease keeps the job longer.</summary>
    public async Task<Result> ExtendAsync(Guid jobId, Guid leaseToken, int? leaseSeconds, CancellationToken cancellationToken)
    {
        var until = runner.Now.AddSeconds(Math.Clamp(leaseSeconds ?? options.Jobs.DefaultLeaseSeconds, 1, MaxLeaseSeconds));
        return await store.ExtendJobAsync(jobId, leaseToken, runner.Now, until, cancellationToken) ? Result.Success() : Result.Failure(WorkflowErrors.Job.LeaseLost);
    }

    private async Task<Result> RunAsync(
        Guid jobId, string? client, Func<EngineContext, CaseWork, Result> command, CancellationToken cancellationToken, ParkedFact fact,
        IEnumerable<DataValue>? named = null) =>
        await store.CaseIdOfJobAsync(jobId, cancellationToken) is { } caseId
            ? await runner.RunAsync(caseId, client, null, command, cancellationToken, useJobDefinition: true, fact: fact, named: named)
            : Result.Failure(WorkflowErrors.Job.NotFound);
}

/// <summary>The people directory: who is in which group and who manages whom, as the client systems say.</summary>
public sealed class DirectoryService(IWorkflowStore store, CaseRunner runner)
{
    public async Task<Result<PersonAvailabilityDto>> GetPersonAsync(Guid subject, CancellationToken cancellationToken)
    {
        var person = await store.FindPersonAsync(subject, cancellationToken);
        return person is null ? WorkflowErrors.Person.NotFound
            : new PersonAvailabilityDto(person.Subject, person.DisplayName, person.Active, person.AwayFrom, person.AwayUntil, person.Deputy);
    }

    public async Task<Result> SetAvailabilityAsync(Guid subject, bool? active, DateTimeOffset? from,
        DateTimeOffset? until, Guid? deputy, CancellationToken cancellationToken)
    {
        if (from > until || deputy == subject)
        {
            return Result.Failure(WorkflowErrors.Action.InputsInvalid);
        }

        var person = await store.FindPersonAsync(subject, cancellationToken);
        if (person is null)
        {
            return Result.Failure(WorkflowErrors.Person.NotFound);
        }

        if (active.HasValue && person.Active != active.Value)
        {
            person.InactiveSince = active.Value ? null : runner.Now;
            person.Active = active.Value;
        }
        person.AwayFrom = from?.UtcDateTime;
        person.AwayUntil = until?.UtcDateTime;
        person.Deputy = deputy;
        person.UpdatedAt = runner.Now;
        await runner.SaveAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> UpsertAsync(PersonRecord person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (!DefinitionFormats.IsClientCode(person.Source))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        if (person.DisplayName?.Length > 200) return Result.Failure(WorkflowErrors.Action.InputsInvalid with { Field = "displayName" });
        if (person.Groups.Any(group => group.Scope is not { Length: >= 1 and <= 100 })) return Result.Failure(WorkflowErrors.Action.InputsInvalid with { Field = "scope" });
        if (person.Groups.Any(group => !DefinitionFormats.IsCode(group.Code)) || person.Managers.Any(manager => !DefinitionFormats.IsCode(manager.Relation) && !DefinitionFormats.IsWord(manager.Relation)))
        {
            return Result.Failure(WorkflowErrors.Person.NotFound with { Type = ErrorType.Validation, Message = "A group code or a relation is not valid." });
        }

        await store.ReplacePersonAsync(person, runner.Now, cancellationToken);
        await runner.SaveAsync(cancellationToken);
        return Result.Success();
    }
}
