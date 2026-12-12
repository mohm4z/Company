using BB.Domain;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;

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

    /// <summary>For who administers tasks: the open tasks, of every definition, of one, or of one of its queues.</summary>
    public async Task<IReadOnlyList<TaskDto>> OpenAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken) =>
        [.. (await store.ListOpenTasksAsync(definitionKey, queueCode, Math.Clamp(take, 1, 200), cancellationToken)).Select(task => TaskDto.Of(task))];

    /// <summary>The queues of the published definitions, with what waits in each and what is held.</summary>
    public async Task<IReadOnlyList<QueueDto>> QueuesAsync(CancellationToken cancellationToken)
    {
        var counts = (await store.QueueCountsAsync(cancellationToken)).ToDictionary(row => (row.DefinitionKey, row.QueueCode), row => (row.Ready, row.Held));
        return [.. (await store.ListDefinitionsAsync(cancellationToken))
            .Where(definition => definition.Status == DefinitionStatus.Published)
            .OrderBy(definition => definition.Key, StringComparer.Ordinal).ThenBy(definition => definition.Scope, StringComparer.Ordinal)
            .SelectMany(definition => definitions.Compile(definition).Document.Queues.OrEmpty().Select(queue =>
            {
                var (ready, held) = counts.GetValueOrDefault((definition.Key, queue.Code));
                return new QueueDto(
                    definition.Key, definition.Scope, queue.Code, queue.Name.En, queue.Name.Ar,
                    queue.EffectiveDistribution.ToString(), queue.CapacityPerPerson, ready, held);
            }))];
    }

    public async Task<IReadOnlyList<TaskDto>> ListAsync(TaskView view, Guid subject, int take, CancellationToken cancellationToken)
    {
        var actor = await runner.ActorAsync(subject, cancellationToken);
        return [.. (await store.ListTasksAsync(view, actor, Math.Clamp(take, 1, 200), cancellationToken)).Select(task => TaskDto.Of(task))];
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
        // A task is read by who may read its case: who holds it, may take it or completed it is among them.
        if (task is null
            || !(actor.Permissions.Contains(CaseService.ReadAllPermission)
                || await runner.MayReadAsync(found.Context, found.Work, actor, cancellationToken)))
        {
            return WorkflowErrors.Task.NotFound;
        }

        return TaskDto.Of(task, CaseService.MayWork(task, actor)
            ? [.. CaseEngine.Offered(found.Context, found.Work, actor, onTask: true).Select(ActionDto.Of)]
            : []);
    }

    public Task<Result<TaskDto>> ClaimAsync(Guid taskId, Guid subject, CancellationToken cancellationToken) =>
        RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Claim(context, work, taskId, actor), cancellationToken);

    public Task<Result<TaskDto>> ReleaseAsync(Guid taskId, Guid subject, CancellationToken cancellationToken) =>
        RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Release(context, work, taskId, actor), cancellationToken);

    public Task<Result<TaskDto>> CompleteAsync(Guid taskId, Guid subject, ActionInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!runner.Fits(input.InputsJson) || !CaseRunner.TryReadMap(input.InputsJson, out var inputs))
        {
            return Task.FromResult<Result<TaskDto>>(WorkflowErrors.Action.InputsInvalid);
        }

        var action = new ManualAction(input.Transition, inputs, input.Comment, input.Reason);
        return RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Complete(context, work, taskId, actor, action), cancellationToken);
    }

    /// <summary>The holder hands the task to another person, who holds it from then on.</summary>
    public async Task<Result<TaskDto>> DelegateAsync(Guid taskId, Guid subject, Guid to, string? comment, CancellationToken cancellationToken)
    {
        // The recipient as the directory knows them: the engine refuses a person the step has no action for.
        var recipient = await runner.PersonAsync(to, cancellationToken);
        return await RunAsync(taskId, subject, (context, work, actor) => CaseEngine.Delegate(context, work, taskId, actor, recipient, comment), cancellationToken);
    }

    /// <summary>An administrator gives the task to a person, or back to its candidates when no person is named.</summary>
    public async Task<Result<TaskDto>> ReassignAsync(Guid taskId, Guid administrator, Guid? to, string? reason, CancellationToken cancellationToken)
    {
        var recipient = to is { } person ? await runner.PersonAsync(person, cancellationToken) : null;
        return await RunAsync(taskId, administrator, (context, work, actor) => CaseEngine.Reassign(context, work, taskId, actor, recipient, reason), cancellationToken);
    }

    private async Task<Result<TaskDto>> RunAsync(Guid taskId, Guid subject, Func<EngineContext, CaseWork, Actor, Result> command, CancellationToken cancellationToken)
    {
        if (await store.CaseIdOfTaskAsync(taskId, cancellationToken) is not { } caseId)
        {
            return WorkflowErrors.Task.NotFound;
        }

        var actor = await runner.ActorAsync(subject, cancellationToken);
        var result = await runner.RunAsync(caseId, null, actor, (context, work) => command(context, work, actor), cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<TaskDto>([.. result.Errors]);
        }

        // A repeat of a request that was applied before finds the task closed: it is read as it stands.
        var (done, engine) = result.Value;
        var task = done.Tasks.FirstOrDefault(candidate => candidate.Id == taskId)
            ?? (await store.TasksOfCaseAsync(caseId, cancellationToken)).FirstOrDefault(candidate => candidate.Id == taskId);
        if (task is null)
        {
            return WorkflowErrors.Task.NotFound;
        }

        return TaskDto.Of(task, CaseService.MayWork(task, actor) ? [.. CaseEngine.Offered(engine, done, actor, onTask: true).Select(ActionDto.Of)] : []);
    }
}

/// <summary>The answers of client systems to the jobs the engine gave them.</summary>
public sealed class JobService(IWorkflowStore store, CaseRunner runner, WorkflowOptions options)
{
    public const int MaxActivation = 100;
    public const int MaxLeaseSeconds = 3600;

    /// <summary>The result of a job as its client system reports it over Kafka, from whichever attempt.</summary>
    public Task<Result> CompleteAsync(Guid jobId, string? resultJson, string? client, CancellationToken cancellationToken) =>
        CompleteAsync(jobId, resultJson, null, client, pull: false, cancellationToken);

    /// <summary>
    /// The result of a job over the pull API. A job a worker took is reported with the token of its lease, and only
    /// by the worker that holds it; a job nobody took needs none.
    /// </summary>
    public Task<Result> CompleteAsync(Guid jobId, string? resultJson, Guid? leaseToken, string? client, CancellationToken cancellationToken) =>
        CompleteAsync(jobId, resultJson, leaseToken, client, pull: true, cancellationToken);

    private async Task<Result> CompleteAsync(Guid jobId, string? resultJson, Guid? leaseToken, string? client, bool pull, CancellationToken cancellationToken)
    {
        DataValue? result = DataValue.Null;
        if (!runner.Fits(resultJson) || (!string.IsNullOrWhiteSpace(resultJson) && !DataValue.TryParse(resultJson, out result)))
        {
            return Result.Failure(WorkflowErrors.Job.ResultInvalid);
        }

        return await RunAsync(
            jobId,
            client,
            (context, work) => CaseEngine.CompleteJob(context, work, jobId, result, leaseToken, pull),
            (context, work) => CaseEngine.ParkOutcome(context, work, jobId, WorkJob.ParkedCompleted, result.ToJson(), null, null),
            cancellationToken);
    }

    public Task<Result> FailAsync(Guid jobId, string errorCode, string? message, string? client, CancellationToken cancellationToken) =>
        FailAsync(jobId, new JobFailure(errorCode, message), client, pull: false, cancellationToken);

    /// <summary>
    /// An attempt failed: a transition takes the failure, another attempt is planned, or the job stops as an incident.
    /// With <paramref name="pull"/> the report comes over the pull API: a job a worker took is failed only by the
    /// worker whose lease still runs.
    /// </summary>
    public Task<Result> FailAsync(Guid jobId, JobFailure failure, string? client, bool pull, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return RunAsync(
            jobId,
            client,
            (context, work) => CaseEngine.FailJob(context, work, jobId, failure.ErrorCode, failure.Message, failure.Retry, failure.Attempt, failure.LeaseToken, pull),
            (context, work) => CaseEngine.ParkOutcome(
                context, work, jobId, failure.Retry ? WorkJob.ParkedFailedRetry : WorkJob.ParkedFailedFinal, null, failure.ErrorCode, failure.Message),
            cancellationToken);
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

        var lease = TimeSpan.FromSeconds(Math.Clamp(leaseSeconds ?? options.Jobs.DefaultLeaseSeconds, 1, MaxLeaseSeconds));
        var left = Math.Clamp(max ?? 10, 1, MaxActivation);
        var owner = string.IsNullOrWhiteSpace(worker) ? "worker" : worker.Length > 200 ? worker[..200] : worker;
        var taken = new List<JobDto>();
        foreach (var type in wanted)
        {
            if (left == 0)
            {
                break;
            }

            var jobs = await store.ActivateJobsAsync(type, owner, () => runner.Now, lease, left, cancellationToken);
            taken.AddRange(jobs.Select(JobDto.Of));
            left -= jobs.Count;
        }

        return new JobBatchDto(taken);
    }

    /// <summary>The worker that holds the lease keeps the job longer. A lease that ran out is not brought back: the job is free for another worker.</summary>
    public async Task<Result> ExtendAsync(Guid jobId, Guid leaseToken, int? leaseSeconds, CancellationToken cancellationToken)
    {
        var now = runner.Now;
        var until = now.AddSeconds(Math.Clamp(leaseSeconds ?? options.Jobs.DefaultLeaseSeconds, 1, MaxLeaseSeconds));
        return await store.ExtendJobAsync(jobId, leaseToken, now, until, cancellationToken) ? Result.Success() : Result.Failure(WorkflowErrors.Job.LeaseLost);
    }

    /// <summary>
    /// The outcome of a job is a fact: when applying it meets a data error of the case, <paramref name="park"/> keeps
    /// it on the job beside the incident, and the worker is answered that it was heard.
    /// </summary>
    private async Task<Result> RunAsync(
        Guid jobId, string? client, Func<EngineContext, CaseWork, Result> command, Func<EngineContext, CaseWork, Result>? park, CancellationToken cancellationToken) =>
        await store.CaseIdOfJobAsync(jobId, cancellationToken) is { } caseId
            ? await runner.RunForJobAsync(caseId, client, command, park, cancellationToken)
            : Result.Failure(WorkflowErrors.Job.NotFound);
}

/// <summary>The people directory: who is in which group and who manages whom, as the client systems say.</summary>
public sealed class DirectoryService(IWorkflowStore store, CaseRunner runner)
{
    public async Task<Result> UpsertAsync(PersonRecord person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);
        if (!DefinitionFormats.IsClientCode(person.Source))
        {
            return Result.Failure(WorkflowErrors.Client.Unknown);
        }

        if (person.Groups.Any(group => !DefinitionFormats.IsCode(group.Code)) || person.Managers.Any(manager => !DefinitionFormats.IsCode(manager.Relation) && !DefinitionFormats.IsWord(manager.Relation)))
        {
            return Result.Failure(WorkflowErrors.Person.NotFound with { Type = ErrorType.Validation, Message = "A group code or a relation is not valid." });
        }

        await store.ReplacePersonAsync(person, runner.Now, cancellationToken);
        await runner.SaveAsync(cancellationToken);
        return Result.Success();
    }
}
