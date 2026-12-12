using System.Globalization;
using System.Text;
using BB.Domain;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Engine;

/// <summary>
/// The case engine: every change to a case goes through one of these commands. Pure — it changes the objects it is
/// given and reports history lines and facts; saving them in one transaction is the caller's part. A command that
/// fails must not be saved.
/// </summary>
public static class CaseEngine
{
    public static Result<CaseWork> Start(EngineContext context, StartRequest request)
    {
        var prepared = PrepareStart(context, request);
        if (prepared.IsFailure)
        {
            return prepared;
        }

        var work = prepared.Value;
        foreach (var kept in request.Kept)
        {
            work.Adopt(kept);
        }

        var run = new Run(context, work, request.Starter);
        var definition = context.Definition;
        var result = run.Guarded(() =>
        {
            run.Line(HistoryKind.CaseOpened, line => line.ToStep = definition.Start.Code);
            run.Tell(FactKind.CaseStarted, fact => fact with { ToStep = definition.Start.Code });
            run.Enter(definition.Start);
            run.Advance();
            return Result.Success();
        });
        return result.IsSuccess ? work : Result.Failure<CaseWork>([.. result.Errors]);
    }

    public static Result<CaseWork> PrepareStart(EngineContext context, StartRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var definition = context.Definition;
        var access = definition.Document.Access;
        if (request.Starter is null && definition.UsesStarter)
        {
            return WorkflowErrors.Case.StarterRequired;
        }

        if (context.Client is { } client && !definition.AllowsClient(client))
        {
            return WorkflowErrors.Client.NotOwner;
        }

        var problems = VariableRules.Check(definition.Document.Variables, request.Variables, whole: true);
        if (problems.Count > 0)
        {
            return Result.Failure<CaseWork>([.. problems.Select(key => WorkflowErrors.Case.VariablesInvalid with { Field = key })]);
        }

        var @case = new WorkflowCase
        {
            Id = Guid.NewGuid(),
            DefinitionId = context.DefinitionId,
            DefinitionKey = definition.Key,
            DefinitionVersion = context.DefinitionVersion,
            Owner = definition.Owner,
            BusinessKey = request.BusinessKey,
            OpenSlot = request.BusinessKey is null ? null : $"{definition.Key}|{request.Scope}|{request.BusinessKey}",
            Scope = request.Scope,
            Status = CaseStatus.Running,
            Step = definition.Start.Code,
            StepVisit = 1,
            StepEnteredAt = context.Now,
            Priority = 5,
            Data = new DataMap(request.Variables).ToJson(),
            StartedBy = request.Starter?.Id,
            StartedByClient = context.Client,
            StartedAt = context.Now,
        };
        @case.RootCaseId = @case.Id;
        var work = new CaseWork(@case, [], []) { IsNew = true };
        var run = new Run(context, work, request.Starter);
        if (context.Client is null && access?.Start is { } rule && request.Starter is { } starter && !run.Matches(rule, starter))
        {
            return WorkflowErrors.Case.StartNotPermitted;
        }

        return work;
    }

    /// <summary>A candidate takes a Ready task.</summary>
    public static Result Claim(EngineContext context, CaseWork work, Guid taskId, Actor actor) =>
        new Run(context, work, actor).Working(run =>
        {
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (!task.IsOpen)
            {
                return WorkflowErrors.Task.Closed;
            }

            if (task.Assignee is { } holder)
            {
                return holder == actor.Id ? Result.Success() : WorkflowErrors.Task.ClaimedByOther;
            }

            if (!Run.IsCandidate(task, actor) || context.AbsentSince.ContainsKey(actor.Id) || run.Barred(actor.Id))
            {
                return WorkflowErrors.Task.NotCandidate;
            }

            if (!run.Admits(task, actor.Id))
            {
                return WorkflowErrors.Task.CapacityReached;
            }

            run.Assign(task, actor.Id, HistoryKind.TaskClaimed, "Claimed");
            return Result.Success();
        });

    /// <summary>
    /// The distribution round gives a waiting task of a push queue to the next free person. Nobody free is no
    /// error: the task waits for the next round.
    /// </summary>
    public static Result Allocate(EngineContext context, CaseWork work, Guid taskId) =>
        new Run(context, work, null).Working(run =>
        {
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (task is { IsOpen: true, Assignee: null, AwaitsAllocation: true })
            {
                run.Distribute(task);
            }

            return Result.Success();
        });

    public static Result ReturnAbsent(EngineContext context, CaseWork work, Guid taskId, Guid expectedHolder, out bool changed)
    {
        changed = false;
        var task = work.Tasks.FirstOrDefault(candidate => candidate.Id == taskId);
        if (work.Case.Status != CaseStatus.Running || task?.Status != WorkTaskStatus.Reserved || task.Assignee != expectedHolder ||
            !context.AbsentSince.TryGetValue(expectedHolder, out var since) ||
            context.QueueFor(work.Case, task.QueueCode)?.ReturnAfterAbsence is not { } grace)
        {
            return Result.Success();
        }

        var run = new Run(context, work, null);
        try
        {
            if (context.Now - since < run.Duration(grace)) return Result.Success();
        }
        catch (EngineDataException error)
        {
            return Result.Failure(WorkflowErrors.Action.DataError with { Message = error.Cause + ": " + error.Message });
        }
        var result = run.Working(current =>
        {
            current.Release(task, expectedHolder, "Absence");
            return Result.Success();
        });
        changed = result.IsSuccess;
        return result;
    }

    /// <summary>The holder gives a task back to its candidates.</summary>
    public static Result Release(EngineContext context, CaseWork work, Guid taskId, Actor actor) =>
        new Run(context, work, actor).Working(run =>
        {
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (!task.IsOpen)
            {
                return WorkflowErrors.Task.Closed;
            }

            if (task.Assignee != actor.Id)
            {
                return WorkflowErrors.Task.NotHolder;
            }

            run.Release(task, actor.Id, "Released");
            return Result.Success();
        });

    /// <summary>The holder hands a task to another person, who holds it from then on.</summary>
    public static Result Delegate(EngineContext context, CaseWork work, Guid taskId, Actor actor, Guid to, string? comment, Actor? recipient = null) =>
        new Run(context, work, actor).Working(run =>
        {
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (!task.IsOpen)
            {
                return WorkflowErrors.Task.Closed;
            }

            if (task.Assignee != actor.Id)
            {
                return WorkflowErrors.Task.NotHolder;
            }

            if (to == actor.Id || context.AbsentSince.ContainsKey(to) || run.Barred(to) || Offered(context, work, recipient ?? Actor.Of(to), onTask: true).Count == 0)
            {
                return WorkflowErrors.Task.NotCandidate;
            }

            if (comment?.Length > 2000) return WorkflowErrors.Action.InputsInvalid with { Field = "comment" };
            if (!run.Admits(task, to)) return WorkflowErrors.Task.CapacityReached;
            task.DelegatedBy = actor.Id;
            run.Hand(task, to, HistoryKind.TaskDelegated, "Delegated", comment);
            return Result.Success();
        });

    /// <summary>
    /// An administrator gives a task to a person, or back to its candidates when no person is named. A reason is
    /// required; whether the caller is an administrator is decided before the engine is called.
    /// </summary>
    public static Result Reassign(EngineContext context, CaseWork work, Guid taskId, Actor administrator, Guid? to, string? reason, Actor? recipient = null) =>
        new Run(context, work, administrator).Working(run =>
        {
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (!task.IsOpen)
            {
                return WorkflowErrors.Task.Closed;
            }

            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000)
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

            if (to is { } person)
            {
                if (context.AbsentSince.ContainsKey(person) || run.Barred(person))
                {
                    return WorkflowErrors.Task.NotCandidate;
                }

                // An administrator hands the task only to a person the step has an action for, as a holder does when
                // delegating: a task in the hands of someone who cannot act on it stops there.
                if (Offered(context, work, recipient ?? Actor.Of(person), onTask: true).Count == 0)
                {
                    return WorkflowErrors.Task.NotCandidate;
                }

                if (task.Assignee != person)
                {
                    if (!run.Admits(task, person)) return WorkflowErrors.Task.CapacityReached;
                    task.DelegatedBy = null;
                    run.Hand(task, person, HistoryKind.TaskReassigned, "Reassigned", reason);
                }

                return Result.Success();
            }

            if (task.Assignee is { } previous)
            {
                task.Status = WorkTaskStatus.Ready;
                task.Assignee = null;
                task.AssignedAt = null;
                task.DelegatedBy = null;
                task.Version++;
                run.Line(HistoryKind.TaskReassigned, line =>
                {
                    line.TaskId = task.Id;
                    line.CommentText = reason;
                });
                run.Tell(FactKind.TaskReleased, fact => fact with { Task = task, Subject = previous, Cause = "Reassigned" });
            }

            return Result.Success();
        });

    /// <summary>A person completes a task with one of the step's manual transitions.</summary>
    public static Result Complete(EngineContext context, CaseWork work, Guid taskId, Actor actor, ManualAction action) =>
        new Run(context, work, actor).Working(run =>
        {
            var @case = work.Case;
            var task = run.TaskOf(taskId);
            if (task is null)
            {
                return WorkflowErrors.Task.NotFound;
            }

            if (!task.IsOpen)
            {
                return WorkflowErrors.Task.Closed;
            }

            if (!@case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (@case.Step != task.Step || @case.StepVisit != task.StepVisit)
            {
                return WorkflowErrors.Action.StepMoved;
            }

            if (task.Assignee is { } holder ? holder != actor.Id : task.HolderOnly)
            {
                return WorkflowErrors.Task.NotHolder;
            }

            if (task.Assignee is null && !Run.IsCandidate(task, actor))
            {
                return WorkflowErrors.Task.NotCandidate;
            }

            var transition = context.Definition.FindTransition(@case.Step, action.Transition);
            if (transition is not { IsTaskAction: true })
            {
                return WorkflowErrors.Action.NotOffered;
            }

            var refusal = run.Refusal(transition, actor, action);
            if (refusal is not null)
            {
                return refusal;
            }

            if (run.Voting() is { } multi)
            {
                return run.Vote(task, transition, multi, actor, action);
            }

            run.Take(action.Inputs);
            task.Status = WorkTaskStatus.Completed;
            task.Outcome = transition.Code;
            task.CompletedBy = actor.Id;
            task.CompletedAt = context.Now;
            task.Assignee ??= actor.Id;
            task.Version++;
            run.Tell(FactKind.TaskCompleted, fact => fact with { Task = task, Subject = actor.Id, Outcome = transition.Code });
            run.Remember(actor);
            run.Move(transition, task.Id, action);
            run.Advance();
            return Result.Success();
        });

    /// <summary>A person takes an action the current step offers on the case itself.</summary>
    public static Result Act(EngineContext context, CaseWork work, Actor actor, ManualAction action) =>
        new Run(context, work, actor).Working(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            var transition = context.Definition.FindTransition(work.Case.Step, action.Transition);
            if (transition is { IsTaskAction: true })
            {
                return WorkflowErrors.Action.TaskRequired;
            }

            if (transition is not { IsCaseAction: true })
            {
                return WorkflowErrors.Action.NotOffered;
            }

            var refusal = run.Refusal(transition, actor, action);
            if (refusal is not null)
            {
                return refusal;
            }

            run.Take(action.Inputs);
            run.Remember(actor);
            run.Move(transition, null, action);
            run.Advance();
            return Result.Success();
        });

    /// <summary>Changes variables from outside; the conditions of the current step are evaluated again.</summary>
    public static Result SetVariables(EngineContext context, CaseWork work, OrderedMap<DataValue> values, Actor? actor) =>
        new Run(context, work, actor).Guarded(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            var problems = VariableRules.Check(context.Definition.Document.Variables, values, whole: false);
            if (problems.Count > 0)
            {
                return Result.Failure([.. problems.Select(key => WorkflowErrors.Case.VariablesInvalid with { Field = key })]);
            }

            var waiting = new List<CaseWork> { work };
            for (var index = 0; index < waiting.Count; index++)
            {
                var member = waiting[index];
                var target = run.For(member);
                target.Take(values);
                target.Line(HistoryKind.VariablesChanged, line => line.Inputs = target.Masked(values));
                waiting.AddRange(member.Children.Where(child => child.Case.IsOpen && child.Case.BranchCode is not null));
            }

            foreach (var member in waiting)
            {
                if (member.Case.Status != CaseStatus.Running) continue;
                var target = run.For(member);
                target.OfferKept();
                target.Advance();
            }
            return Result.Success();
        });

    /// <summary>Stops the case: its open tasks and jobs are cancelled and it never moves again.</summary>
    public static Result Cancel(EngineContext context, CaseWork work, string reason, Actor? actor) =>
        new Run(context, work, actor).Guarded(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (!work.Case.IsRoot)
            {
                return WorkflowErrors.Case.NotRoot;
            }

            if (reason.Length > 2000) return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            run.CancelBy(reason);
            return Result.Success();
        });

    /// <summary>
    /// Stops the whole tree for a while: its tasks cannot be worked, its timers stop counting, and what client
    /// systems report meanwhile waits. Nothing is lost: Resume goes on from the same point.
    /// </summary>
    public static Result Suspend(EngineContext context, CaseWork work, string? reason, Actor? actor) =>
        new Run(context, work, actor).Guarded(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (!work.Case.IsRoot)
            {
                return WorkflowErrors.Case.NotRoot;
            }

            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000)
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

            if (work.Case.Status == CaseStatus.Faulted) return WorkflowErrors.Case.Faulted;
            foreach (var member in work.Tree().Where(member => member.Case.Status == CaseStatus.Running).ToList())
            {
                run.For(member).Hold(reason);
            }

            return Result.Success();
        });

    /// <summary>
    /// The tree runs again: tasks return to their people, timers count the time that was left, and what waited is
    /// applied — the outcome of a job, the messages a step waits for, then whatever is automatic.
    /// </summary>
    public static Result Resume(EngineContext context, CaseWork work, string? reason, Actor? actor) =>
        new Run(context, work, actor).Guarded(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (!work.Case.IsRoot)
            {
                return WorkflowErrors.Case.NotRoot;
            }

            if (work.Case.Status != CaseStatus.Suspended)
            {
                return WorkflowErrors.Case.NotSuspended;
            }

            if (reason?.Length > 2000) return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            var members = work.Tree().Where(member => member.Case.Status == CaseStatus.Suspended).ToList();
            foreach (var member in members)
            {
                run.For(member).Unhold(reason);
            }

            // The root first, then its children in the order they were opened.
            foreach (var member in members.Where(member => member.Case.Status == CaseStatus.Running))
            {
                run.For(member).Continue();
            }

            return Result.Success();
        });

    /// <summary>
    /// An operator's repair: the case is put at another step of its own flow. The leftovers of the visit are closed,
    /// no exit or transition effect runs, and the step is entered as usual.
    /// </summary>
    public static Result MoveTo(EngineContext context, CaseWork work, string to, string? reason, Actor? actor) =>
        new Run(context, work, actor).Guarded(run =>
        {
            if (run.Suspended) return WorkflowErrors.Case.Suspended;
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000)
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

            if (!run.Region().Contains(to))
            {
                return WorkflowErrors.Action.NotOffered with { Message = $"Step '{to}' is not in the flow of this case." };
            }

            if (work.Case.Status == CaseStatus.Faulted) run.Unhold(reason, fault: true);
            run.Jump(to, reason);
            return Result.Success();
        });

    /// <summary>The open cases of a tree that a version move takes along: the ones on the version it moves from.</summary>
    private static List<CaseWork> Moving(CaseWork work, VersionMove move) =>
        [.. work.Root.Tree().Where(member => member.Case.IsOpen && member.Case.DefinitionId == move.FromDefinitionId)];

    /// <summary>
    /// Why the tree of a case cannot follow a version move as it stands; empty when it can. A case moves when its
    /// step, the steps of its open tasks and jobs, its queues and the transitions its timers wait for all exist in
    /// the other version, each of the same kind.
    /// </summary>
    public static IReadOnlyList<string> VersionMoveProblems(EngineContext context, CaseWork work, VersionMove move)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(move);
        var target = move.Target.Compiled;
        var problems = new List<string>();
        var moving = Moving(work, move);
        if (moving.Count == 0)
        {
            problems.Add("No open case of the tree is on the version the plan moves.");
        }

        foreach (var member in moving)
        {
            var source = context.Of(member.Case).Compiled;
            var step = move.StepOf(member.Case.Step);
            if (target.FindStep(step) is not { } to)
            {
                problems.Add($"Step '{step}' is not in version {move.Target.Version}.");
                continue;
            }

            var variables = DataValue.Parse(member.Case.Data).AsMap() ?? OrderedMap<DataValue>.Empty;
            foreach (var key in VariableRules.Check(target.Document.Variables, variables, whole: true))
            {
                problems.Add($"Stored variable '{key}' is incompatible with version {move.Target.Version}.");
            }

            if (source.FindStep(member.Case.Step) is { Kind: StepKind.Fork } forkStep
                && (forkStep.Join != to.Join
                    || !forkStep.Branches.OrEmpty().Select(branch => branch.Code).ToHashSet(StringComparer.Ordinal)
                        .SetEquals(to.Branches.OrEmpty().Select(branch => branch.Code))
                    || !forkStep.EndEarlyOn.OrEmpty().ToHashSet(StringComparer.Ordinal).SetEquals(to.EndEarlyOn.OrEmpty())))
            {
                problems.Add($"The open join at '{step}' has different completion rules or branches in the target.");
            }

            if (source.FindStep(member.Case.Step) is { } from && from.Kind != to.Kind)
            {
                problems.Add($"Step '{member.Case.Step}' is a {from.Kind} and step '{step}' of version {move.Target.Version} is a {to.Kind}.");
            }

            if (member.Case is { BranchCode: { } branch, ParentStep: { } fork }
                && member.Parent is { } parent
                && parent.Case.DefinitionId == member.Case.DefinitionId
                && !(target.FindStep(move.StepOf(fork))?.Branches.OrEmpty().Any(known => known.Code == branch) ?? false))
            {
                problems.Add($"Branch '{branch}' of step '{move.StepOf(fork)}' is not in version {move.Target.Version}.");
            }

            foreach (var task in member.Tasks.Where(task => task.IsOpen))
            {
                if (target.FindStep(move.StepOf(task.Step))?.Task is null)
                {
                    problems.Add($"The open task of step '{task.Step}' has no task step to belong to in version {move.Target.Version}.");
                }
                else if (task.QueueCode is { } queue && target.FindQueue(queue) is null)
                {
                    problems.Add($"Queue '{queue}' of an open task is not in version {move.Target.Version}.");
                }
            }

            foreach (var job in member.Jobs.Where(job => job.IsOpen))
            {
                if (target.FindStep(move.StepOf(job.Step))?.Job?.Type != job.JobType)
                {
                    problems.Add($"The open job '{job.JobType}' of step '{job.Step}' has no job step of its type in version {move.Target.Version}.");
                }
            }

            foreach (var timer in member.Timers.Where(timer => timer.Status is TimerStatus.Pending or TimerStatus.Held))
            {
                if (timer.Kind == TimerKind.Transition
                    && !target.ExitsOf(step).Any(exit => exit.Code == timer.Ref && exit.Trigger == TransitionTrigger.Timer))
                {
                    problems.Add($"The timer of transition '{timer.Ref}' has no timer transition to follow from step '{step}' in version {move.Target.Version}.");
                }
                else if (timer.Kind == TimerKind.Escalation
                    && member.Tasks.FirstOrDefault(task => task.Id == timer.TaskId) is { } escalated
                    && int.TryParse(timer.Ref, NumberStyles.None, CultureInfo.InvariantCulture, out var entry)
                    && (target.FindStep(move.StepOf(escalated.Step))?.Task?.Escalation.OrEmpty().Count ?? 0) <= entry)
                {
                    problems.Add($"The escalation that waits on the task of step '{escalated.Step}' is not in version {move.Target.Version}.");
                }
            }
        }

        return problems;
    }

    /// <summary>
    /// Moves the open cases of a tree that are on one version of a definition to another version of it. The cases
    /// stay where they are: nothing is entered again, no task changes hands, a timer that runs keeps its due time.
    /// What the other version adds to the step a case waits in begins at the next visit of that step.
    /// </summary>
    public static Result ChangeVersion(EngineContext context, CaseWork work, VersionMove move, Actor? actor)
    {
        var problems = VersionMoveProblems(context, work, move);
        if (problems.Count > 0)
        {
            return Result.Failure(WorkflowErrors.Migration.NotMovable with { Message = string.Join(" ", problems) });
        }

        var moving = Moving(work, move);
        return new Run(context, moving[0], actor).Guarded(run =>
        {
            foreach (var member in moving)
            {
                run.For(member).Repin(move);
            }

            return Result.Success();
        });
    }

    /// <summary>
    /// Writes down a data error that refused a trigger. Nothing of the trigger was kept, so the incident is recorded
    /// on the case as it was read again.
    /// </summary>
    public static Result RecordFault(EngineContext context, CaseWork work, string cause, string details, ParkedFact? fact = null, IReadOnlyList<Guid>? receivers = null) =>
        new Run(context, work, null).Guarded(run =>
        {
            if (work.Case.IsOpen)
            {
                var incident = run.Raise(IncidentKind.MoveFailed, cause, fact?.Id, details);
                incident.TriggerKind = fact?.Kind ?? "Command";
                if (fact is not null)
                {
                    incident.ParkedFactJson = System.Text.Json.JsonSerializer.Serialize(fact);
                    run.Hold(cause, fault: true);
                    if (fact.Kind == ParkedFact.Delivery)
                    {
                        var root = work.Root;
                        var message = new IncomingMessage(fact.Id, fact.Name!, DataValue.Parse(fact.Data!));
                        foreach (var copy in root.Messages.Where(m => m.MessageId == fact.Id && m.DeferredForCaseId == work.Case.Id).ToList())
                            root.Remove(copy);
                        foreach (var sibling in root.Tree().Where(m => m != work && receivers?.Contains(m.Case.Id) == true))
                        {
                            if (Problems(context.Of(sibling.Case).Compiled, message, out var declaration).Length == 0 && declaration is not null)
                                run.For(root).Keep(message, declaration, sibling.Case.Id);
                        }
                    }
                }
            }

            return Result.Success();
        });

    /// <summary>A timer failed too many times and was given up: an incident says so, and the case goes on.</summary>
    public static Result GiveUpTimer(EngineContext context, CaseWork work, Guid timerId, string? error) =>
        new Run(context, work, null).Guarded(run =>
        {
            if (work.Case.IsOpen && work.Timers.FirstOrDefault(candidate => candidate.Id == timerId) is { Status: TimerStatus.Failed })
            {
                run.Raise(IncidentKind.TimerFailing, null, timerId, error);
            }

            return Result.Success();
        });

    /// <summary>An operator says the cause of an incident is gone: the engine tries again what the incident stopped.</summary>
    public static Result ResolveIncident(EngineContext context, CaseWork work, Guid incidentId, Actor? actor)
    {
        var incident = work.Incidents.FirstOrDefault(candidate => candidate.Id == incidentId && candidate.IsOpen);
        if (incident is null) return Result.Failure(WorkflowErrors.Incident.NotFound);
        if (incident.ParkedFactJson is null)
        {
            return new Run(context, work, actor).Working(run => run.Repair(incident));
        }

        if (work.Root.Case.Status == CaseStatus.Suspended) return Result.Failure(WorkflowErrors.Case.Suspended);
        var fact = System.Text.Json.JsonSerializer.Deserialize<ParkedFact>(incident.ParkedFactJson);
        if (fact is null || work.Case.Status != CaseStatus.Faulted || work.Case.StepVisit != incident.StepVisit || fact.Id != incident.RefId)
        {
            return Result.Failure(WorkflowErrors.Incident.StillFailing);
        }

        // A refused replay discards the release and preserves the original fact in the same unit of work.
        var released = new Run(context, work, actor).Guarded(run =>
        {
            run.Unhold("Fault repaired", fault: true);
            return Result.Success();
        });
        if (released.IsFailure) return released;

        Result replay;
        if (fact.Kind == ParkedFact.Delivery)
        {
            replay = Deliver(context, work, new IncomingMessage(fact.Id, fact.Name!, DataValue.Parse(fact.Data!)), work.Case.Id);
        }
        else if (fact.Kind == ParkedFact.DueTimer && work.Timers.Any(timer => timer.Id == fact.Id && timer.IsPending))
        {
            replay = FireTimer(context, work, fact.Id);
        }
        else if (work.Jobs.FirstOrDefault(job => job.Id == fact.Id && job.IsOpen && job.StepVisit == incident.StepVisit) is { } job &&
                 fact.Kind is ParkedFact.CompletedJob or ParkedFact.FailedJob)
        {
            replay = new Run(context, work, actor).Guarded(run =>
            {
                if (fact.Kind == ParkedFact.CompletedJob)
                {
                    run.Finish(job, DataValue.Parse(fact.Data!));
                }
                else
                {
                    run.Fail(job, fact.Name!, fact.Data, fact.Retry);
                }
                return Result.Success();
            });
        }
        else
        {
            replay = Result.Failure(WorkflowErrors.Incident.StillFailing);
        }

        if (replay.IsFailure)
        {
            return Result.Failure(WorkflowErrors.Incident.StillFailing with { Message = replay.Errors.First().Message });
        }

        return new Run(context, work, actor).Guarded(run =>
        {
            if (incident.IsOpen) run.Settle(incident, "Resolved");
            incident.ParkedFactJson = null;
            return Result.Success();
        });
    }

    /// <summary>
    /// A client system reports the result of a job, from whichever attempt: work done is work done. The case leaves
    /// the job step. On a suspended tree the result waits on the job until the tree is resumed.
    /// </summary>
    public static Result CompleteJob(EngineContext context, CaseWork work, Guid jobId, DataValue result, Guid? leaseToken = null) =>
        new Run(context, work, null).Guarded(run =>
        {
            var job = work.Jobs.FirstOrDefault(candidate => candidate.Id == jobId);
            if (job is null)
            {
                return WorkflowErrors.Job.NotFound;
            }

            if (!job.IsOpen)
            {
                return WorkflowErrors.Job.StaleAttempt;
            }

            if (leaseToken is { } token && token != job.LeaseToken)
            {
                return WorkflowErrors.Job.LeaseLost;
            }

            if (job.Parked == WorkJob.ParkedCompleted)
            {
                return Result.Success();
            }

            if (run.Suspended)
            {
                run.Park(job, WorkJob.ParkedCompleted, result.ToJson(), null, null);
                return Result.Success();
            }

            run.Finish(job, result);
            return Result.Success();
        });

    /// <summary>
    /// A client system reports that an attempt of a job failed. In order: the 'jobFailed' transition of this error
    /// code; another attempt after a growing wait, when one is asked for and retries are left; the 'jobFailed'
    /// transition of any error; else the job stops as an incident and the case waits for a person.
    /// </summary>
    public static Result FailJob(
        EngineContext context, CaseWork work, Guid jobId, string errorCode, string? message, bool retry = false, int? attempt = null, Guid? leaseToken = null) =>
        new Run(context, work, null).Guarded(run =>
        {
            var job = work.Jobs.FirstOrDefault(candidate => candidate.Id == jobId);
            if (job is null)
            {
                return WorkflowErrors.Job.NotFound;
            }

            if (!job.IsOpen || (attempt is { } reported && reported != job.Attempt))
            {
                return WorkflowErrors.Job.StaleAttempt;
            }

            if ((job.Status == WorkJobStatus.Leased && (leaseToken is null || job.LeaseUntil <= context.Now))
                || (leaseToken is { } token && token != job.LeaseToken))
            {
                return WorkflowErrors.Job.LeaseLost;
            }

            if (errorCode.Length > 100) return WorkflowErrors.Action.InputsInvalid with { Field = "errorCode" };
            if (message?.Length > 2000) return WorkflowErrors.Action.InputsInvalid with { Field = "message" };

            // Nothing is being attempted, or an outcome waits already: one more failure changes nothing.
            if (job.Status is WorkJobStatus.Incident or WorkJobStatus.Waiting || job.Parked is not null)
            {
                return Result.Success();
            }

            if (run.Suspended)
            {
                run.Park(job, retry ? WorkJob.ParkedFailedRetry : WorkJob.ParkedFailedFinal, null, errorCode, message);
                return Result.Success();
            }

            run.Fail(job, errorCode, message, retry);
            return Result.Success();
        });

    /// <summary>
    /// A due timer fires: its transition is taken, or its task is marked overdue. A timer of a step visit the case has
    /// left is cancelled instead; one that is not pending or not due yet is left alone.
    /// </summary>
    public static Result FireTimer(EngineContext context, CaseWork work, Guid timerId)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var timer = work.Timers.FirstOrDefault(candidate => candidate.Id == timerId);
        if (timer is null || !timer.IsPending || timer.DueAt > context.Now)
        {
            return Result.Success();
        }

        return new Run(context, work, null).Guarded(run =>
        {
            timer.Version++;
            var task = timer.TaskId is { } taskId ? run.TaskOf(taskId) : null;
            if (!work.Case.IsOpen || timer.StepVisit != work.Case.StepVisit || ((timer.Kind is TimerKind.TaskDue or TimerKind.Escalation) && task is not { IsOpen: true }))
            {
                timer.Status = TimerStatus.Cancelled;
                return Result.Success();
            }

            timer.Status = TimerStatus.Fired;
            if (timer.Kind is TimerKind.JobTimeout or TimerKind.JobRetry)
            {
                return run.JobTimer(timer);
            }

            if (timer.Kind == TimerKind.Escalation && task is not null)
            {
                return run.Escalate(task, timer);
            }

            if (timer.Kind == TimerKind.TaskDue)
            {
                run.Line(HistoryKind.TaskOverdue, line =>
                {
                    line.TaskId = timer.TaskId;
                    line.RefId = timer.Id;
                });
                run.Tell(FactKind.TaskOverdue, fact => fact with { Task = task });
                return Result.Success();
            }

            var transition = context.Definition.FindTransition(work.Case.Step, timer.Ref)
                ?? throw new EngineDataException($"Step '{work.Case.Step}' has no transition '{timer.Ref}'.");
            if (!RuleEvaluator.Holds(transition.Condition, run.Scope()))
            {
                run.Line(HistoryKind.TimerSkipped, line =>
                {
                    line.Transition = transition.Code;
                    line.RefId = timer.Id;
                });
                return Result.Success();
            }

            run.Move(transition, null, null);
            run.Advance();
            return Result.Success();
        });
    }

    /// <summary>
    /// A message arrives for an open case. A step that waits for it takes its first message transition of that name
    /// whose condition holds. Otherwise the declaration decides: the message is kept for a later step, or refused.
    /// </summary>
    public static Result<DeliveryOutcome> Deliver(EngineContext context, CaseWork work, IncomingMessage message, Guid? onlyReceiver = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(message);
        var root = work.Root;
        if (!root.Case.IsOpen)
        {
            return WorkflowErrors.Case.Closed;
        }

        // Every open case of the tree reads the message from its own definition: the root first, then its children.
        var receivers = new List<(CaseWork Work, MessageDeclaration Declaration)>();
        Error[] problems = [WorkflowErrors.Message.Unknown];
        foreach (var member in root.Tree().Where(member => member.Case.IsOpen && (onlyReceiver == null || member.Case.Id == onlyReceiver)))
        {
            var found = Problems(context.Of(member.Case).Compiled, message, out var declared);
            if (declared is null)
            {
                continue;
            }

            if (found.Length > 0)
            {
                problems = found;
            }
            else
            {
                receivers.Add((member, declared));
            }
        }

        if (receivers.Count == 0)
        {
            return Result.Failure<DeliveryOutcome>(problems);
        }

        var declaration = receivers[0].Declaration;
        var outcome = DeliveryOutcome.Applied;
        var result = new Run(context, root, null).Guarded(run =>
        {
            var taken = false;
            if (run.Suspended)
            {
                foreach (var (member, declared) in receivers)
                {
                    run.Keep(message, declared, member.Case.Id);
                }

                outcome = DeliveryOutcome.Kept;
                return Result.Success();
            }

            root.ReceivingCases = [.. receivers.Select(r => r.Work.Case.Id)];
            foreach (var (member, declared) in receivers)
            {
                root.ReceivingCaseId = member.Case.Id;
                if (member.Case.Status == CaseStatus.Faulted)
                {
                    run.Keep(message, declared, member.Case.Id);
                    outcome = DeliveryOutcome.Kept;
                    taken = true;
                    continue;
                }
                var receiver = run.For(member);
                if (member.Case.IsOpen && receiver.Receive(message.Name, message.MessageId, message.Payload, null))
                {
                    receiver.Advance();
                    taken = true;
                }
            }

            root.ReceivingCaseId = null;
            if (taken)
            {
                return Result.Success();
            }

            if (!run.Suspended && declaration.EffectiveWhenNotAwaited == WhenNotAwaited.Refuse)
            {
                return WorkflowErrors.Message.NotAwaited;
            }

            run.Keep(message, declaration);
            outcome = DeliveryOutcome.Kept;
            return Result.Success();
        });
        return result.IsSuccess ? outcome : Result.Failure<DeliveryOutcome>([.. result.Errors]);
    }

    /// <summary>Retries a single receiver's durable copy after a broadcast or suspension.</summary>
    public static Result OfferDeferred(EngineContext context, CaseWork work, Guid rowId) =>
        new Run(context, work, null).Guarded(run =>
        {
            var root = work.Root;
            var kept = root.Messages.FirstOrDefault(m => m.Id == rowId && m.DeferredForCaseId == work.Case.Id);
            if (kept is null || work.Case.Status != CaseStatus.Running || run.Suspended) return Result.Success();
            var message = new IncomingMessage(kept.MessageId, kept.Name, DataValue.Parse(kept.Payload));
            if (Problems(context.Of(work.Case).Compiled, message, out var declaration).Length > 0 || declaration is null)
                return WorkflowErrors.Message.PayloadInvalid;
            if (run.Receive(message.Name, message.MessageId, message.Payload, kept))
            {
                run.Advance();
            }
            else if (declaration.EffectiveWhenNotAwaited == WhenNotAwaited.Keep)
            {
                kept.ExpiresAt = context.Now + (declaration.KeepFor is null ? context.KeepMessagesFor : run.Duration(declaration.KeepFor));
            }
            else root.Remove(kept);
            return Result.Success();
        });

    /// <summary>
    /// Messages kept for the business key while no case existed come under the open case, and its step is offered them.
    /// </summary>
    public static Result Adopt(EngineContext context, CaseWork work, IReadOnlyList<KeptMessage> kept) =>
        new Run(context, work, null).Guarded(run =>
        {
            ArgumentNullException.ThrowIfNull(kept);
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            foreach (var message in kept)
            {
                work.Adopt(message);
            }

            run.OfferKept();
            run.Advance();
            return Result.Success();
        });

    /// <summary>
    /// Offers the messages a tree keeps to its open cases again. Entering a step offers them; this is for a condition
    /// that reads the time or a setting and holds now, though nothing moved the case since the message came.
    /// </summary>
    public static Result OfferKept(EngineContext context, CaseWork work) =>
        new Run(context, work, null).Guarded(run =>
        {
            foreach (var member in work.Root.Tree().Where(member => member.Case.Status == CaseStatus.Running).ToList())
            {
                var kept = work.Root.Messages.Count;
                var target = run.For(member);
                target.OfferKept();
                if (work.Root.Messages.Count != kept)
                {
                    target.Advance();
                }
            }

            return Result.Success();
        });

    /// <summary>
    /// A message whose declaration has `starts` opens a case: the variables of the case are read from its payload.
    /// </summary>
    public static Result<CaseWork> StartByMessage(EngineContext context, IncomingMessage message, StartRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(request);
        var problems = Problems(context.Definition, message, out var declaration);
        if (problems.Length > 0 || declaration is null)
        {
            return Result.Failure<CaseWork>(problems);
        }

        if (declaration.Starts is not { } starts)
        {
            return WorkflowErrors.Message.NotAwaited;
        }

        var scope = new RuleScope
        {
            Vars = OrderedMap<DataValue>.Empty,
            Now = context.Now,
            Message = message.Payload,
            Case = DataValue.MapOf(
                ("businessKey", request.BusinessKey is null ? DataValue.Null : DataValue.Of(request.BusinessKey)),
                ("scope", request.Scope)),
        };
        var variables = starts.Variables.OrEmpty()
            .Select(entry => KeyValuePair.Create(entry.Key, RuleEvaluator.Resolve(entry.Value, scope)))
            .Where(entry => entry.Value is not DataNull)
            .ToOrderedMap();
        return Start(context, request with { Variables = variables });
    }

    /// <summary>Whether the definition declares the message and its payload fits the declaration.</summary>
    public static Error[] Problems(CompiledDefinition definition, IncomingMessage message, out MessageDeclaration? declaration)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(message);
        declaration = definition.FindMessage(message.Name);
        if (declaration is null)
        {
            return [WorkflowErrors.Message.Unknown];
        }

        return message.Payload.AsMap() is { } payload
            ? [.. VariableRules.Check(declaration.Payload, payload, whole: true).Select(key => WorkflowErrors.Message.PayloadInvalid with { Field = key })]
            : [WorkflowErrors.Message.PayloadInvalid];
    }

    public static IReadOnlyList<(Transition Action, string? Refusal)> Decisions(EngineContext context, CaseWork work, Actor actor, WorkTask? task = null)
    {
        var run = new Run(context, work, actor);
        string? Refusal(Transition action)
        {
            if (!work.Case.IsOpen || (task is not null && !task.IsOpen)) return WorkflowErrors.Case.Closed.Code;
            if (work.Root.Case.Status == CaseStatus.Suspended) return WorkflowErrors.Case.Suspended.Code;
            if (work.Case.Status == CaseStatus.Faulted) return WorkflowErrors.Case.Faulted.Code;
            if (task?.Assignee is { } holder && holder != actor.Id) return WorkflowErrors.Task.NotHolder.Code;
            if (task is { Assignee: null } && (!Run.IsCandidate(task, actor) || context.AbsentSince.ContainsKey(actor.Id))) return WorkflowErrors.Task.NotCandidate.Code;
            if (!run.Permitted(action, actor)) return WorkflowErrors.Action.NotPermitted.Code;
            if (task is { Assignee: null, HolderOnly: true }) return WorkflowErrors.Task.NotHolder.Code;
            return RuleEvaluator.Holds(action.Condition, run.Scope()) ? null : WorkflowErrors.Action.ConditionFalse.Code;
        }
        return [.. context.Of(work.Case).Compiled.ExitsOf(work.Case.Step)
            .Where(action => task is null ? action.IsCaseAction : action.IsTaskAction)
            .Select(action => (action, Refusal(action)))];
    }

    /// <summary>The manual transitions of the current step this person may take now.</summary>
    public static IReadOnlyList<Transition> Offered(EngineContext context, CaseWork work, Actor actor, bool onTask)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        if (work.Case.Status != CaseStatus.Running || work.Root.Case.Status == CaseStatus.Suspended)
        {
            return [];
        }

        var run = new Run(context, work, actor);
        return [.. context.Definition.ExitsOf(work.Case.Step)
            .Where(exit => (onTask ? exit.IsTaskAction : exit.IsCaseAction) && run.Permitted(exit, actor) && RuleEvaluator.Holds(exit.Condition, run.Scope()))];
    }

    /// <summary>
    /// Whether a person may read a case: someone who started a case of its tree, who holds, may take or did work
    /// in it, or whom the definition of the case lets read or administer its cases.
    /// </summary>
    public static bool MayRead(EngineContext context, CaseWork work, Actor actor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(actor);
        var id = DataValue.Of(actor.Id.ToString("D"));
        foreach (var member in work.Root.Tree())
        {
            if (member.Case.StartedBy == actor.Id
                || member.Tasks.Any(task => task.Assignee == actor.Id || task.CompletedBy == actor.Id || (task.IsOpen && task.Assignee is null && Run.IsCandidate(task, actor)))
                || (DataValue.Parse(member.Case.StepActors).AsMap() is { } ledger && ledger.Values.Any(people => people.AsList().OrEmpty().Contains(id))))
            {
                return true;
            }
        }

        var access = context.Definition.Document.Access;
        var run = new Run(context, work, actor);
        return (access?.Read is { } read && run.Matches(read, actor)) || (access?.Administer is { } administer && run.Matches(administer, actor));
    }

    /// <summary>Something a definition or the data of a case makes impossible; the cause is one of a closed list.</summary>
    private sealed class EngineDataException(string message, string cause = "ValueInvalid") : Exception(message)
    {
        public string Cause { get; } = cause;
    }

    /// <summary>What a command answers: success, or the errors that refuse it.</summary>
    private readonly struct Answer(Result result)
    {
        public Result Result { get; } = result;

        public static implicit operator Answer(Error error) => new(Result.Failure(error));

        public static implicit operator Answer(Result result) => new(result);
    }

    private sealed class Run
    {
        private readonly EngineContext _context;
        private readonly CompiledDefinition _definition;
        private readonly Dictionary<CaseWork, Run> _runs;
        private readonly AutomaticBudget _budget;

        private sealed class AutomaticBudget(int remaining)
        {
            private readonly Stack<Action> _pending = [];
            private List<Action>? _next;

            // A step can open children, finish its parent, or consume another kept message.
            // Drain their continuations in document order without nesting CLR calls.
            public void Dispatch(Action action)
            {
                if (_next is { } nested)
                {
                    nested.Add(action);
                    return;
                }
                _pending.Push(action);
                try
                {
                    while (_pending.TryPop(out var item))
                    {
                        _next = [];
                        item();
                        for (var i = _next.Count - 1; i >= 0; i--) _pending.Push(_next[i]);
                    }
                }
                finally
                {
                    _next = null;
                    _pending.Clear();
                }
            }

            public void Charge()
            {
                if (remaining-- <= 0)
                {
                    throw new EngineDataException("The command exceeded its automatic step budget.", "AutoCapReached");
                }
            }
        }
        private readonly CaseWork _work;
        private readonly Actor? _actor;
        private OrderedMap<DataValue> _vars;
        private OrderedMap<DataValue> _arrivals;
        private DataValue? _message;

        /// <summary>The entry of the actor ledger that names the last person who acted in the case, whatever the step.</summary>
        private const string LastActor = "~last";

        /// <summary>The task whose action moves the case right now: `holder` in a notify effect means its holder.</summary>
        private WorkTask? _acted;
        private bool _entering;

        public Run(EngineContext context, CaseWork work, Actor? actor)
            : this(context, work, actor, [], new AutomaticBudget(context.MaxAutomaticSteps))
        {
        }

        /// <summary>One run per case the command touches; they share the command, and are saved or dropped together.</summary>
        private Run(EngineContext context, CaseWork work, Actor? actor, Dictionary<CaseWork, Run> runs, AutomaticBudget budget)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(work);
            _context = context;
            _work = work;
            _actor = actor;
            _definition = context.Of(work.Case).Compiled;
            _vars = DataValue.Parse(work.Case.Data).AsMap() ?? OrderedMap<DataValue>.Empty;
            _arrivals = DataValue.Parse(work.Case.Arrivals).AsMap() ?? OrderedMap<DataValue>.Empty;
            _budget = budget;
            _runs = runs;
            _runs[work] = this;
        }

        /// <summary>The run of another case of the tree within the same command.</summary>
        public Run For(CaseWork work) => _runs.TryGetValue(work, out var run) ? run : new Run(_context, work, _actor, _runs, _budget);

        private WorkflowCase Case => _work.Case;

        public Result Guarded(Func<Run, Answer> command) => Guarded(() => command(this));

        public Result Guarded(Func<Answer> command)
        {
            try
            {
                var result = command().Result;
                if (result.IsSuccess)
                {
                    // Every case the command touched moves its row version: two commands that touch one case never both win.
                    foreach (var run in _runs.Values)
                    {
                        var data = new DataMap(run._vars).ToJson();
                        if (Encoding.UTF8.GetByteCount(data) > _context.MaxDataBytes)
                        {
                            throw new EngineDataException("The case data exceeds the configured byte limit.", "DataTooLarge");
                        }

                        run.Case.Data = data;
                        run.Case.Arrivals = new DataMap(run._arrivals).ToJson();
                        run.Case.Version++;
                    }

                    if (!_runs.ContainsKey(_work.Root))
                    {
                        _work.Root.Case.Version++;
                    }
                }

                return result;
            }
            catch (EngineDataException exception)
            {
                return Result.Failure(WorkflowErrors.Action.DataError with { Message = exception.Cause + ": " + exception.Message });
            }
        }

        public RuleScope Scope(DataValue? job = null) => new()
        {
            Vars = _vars,
            Now = _context.Now,
            Job = job,
            Step = DataValue.MapOf(("votes", Tally())),
            Message = _message,
            Branches = _arrivals.Find("branches"),
            Calls = _arrivals.Find("calls"),
            Settings = _context.Settings.GetValueOrDefault(Case.DefinitionId),
            Case = DataValue.MapOf(
                ("id", Case.Id.ToString("D")),
                ("businessKey", Case.BusinessKey is null ? DataValue.Null : DataValue.Of(Case.BusinessKey)),
                ("scope", Case.Scope),
                ("priority", Case.Priority),
                ("starter", Case.StartedBy is { } starter ? DataValue.Of(starter.ToString("D")) : DataValue.Null),
                ("startedAt", RuleEvaluator.Stamp(Case.StartedAt))),
            Actor = _actor is null
                ? null
                : DataValue.MapOf(
                    ("id", _actor.Id.ToString("D")),
                    ("kind", "user"),
                    ("groups", DataValue.ListOf(_actor.Groups.Where(group => !group.Contains('@')).Order(StringComparer.Ordinal).Select(DataValue.Of)))),
        };

        /// <summary>
        /// The votes of this visit per action. At a multi-person step an action nobody chose counts zero: a rule that
        /// compares it would otherwise read nothing and never hold.
        /// </summary>
        private DataValue Tally()
        {
            var votes = DataValue.Parse(Case.Participants).Find("votes")?.AsMap() ?? OrderedMap<DataValue>.Empty;
            if (_definition.FindStep(Case.Step)?.Task?.Multi is not null)
            {
                foreach (var action in _definition.ExitsOf(Case.Step).Where(exit => exit.IsTaskAction && votes.Find(exit.Code) is null))
                {
                    votes = votes.Set(action.Code, DataValue.Of(0m));
                }
            }

            return new DataMap(votes);
        }

        public WorkTask? TaskOf(Guid id) => _work.Tasks.FirstOrDefault(task => task.Id == id);

        // ---- moving ---------------------------------------------------------------------------------------------

        /// <summary>Takes automatic transitions until none holds or the case closes.</summary>
        public void Advance() => Schedule(() =>
        {
            if (Case.Status != CaseStatus.Running) return;
            var scope = Scope();
            var next = _definition.ExitsOf(Case.Step)
                .FirstOrDefault(exit => exit.Trigger == TransitionTrigger.Automatic && RuleEvaluator.Holds(exit.Condition, scope));
            if (next is null) return;
            Move(next, null, null);
            Advance();
        });

        private void Schedule(Action action)
        {
            var message = _message;
            _budget.Dispatch(() =>
            {
                var previous = _message;
                _message = message;
                try { action(); }
                finally { _message = previous; }
            });
        }

        public void Move(Transition transition, Guid? taskId, ManualAction? action, DataValue? jobContext = null)
        {
            if (transition.Trigger is TransitionTrigger.Automatic or TransitionTrigger.Joined)
            {
                _budget.Charge();
            }

            var from = _definition.StepOf(Case.Step);
            var to = _definition.StepOf(transition.To);
            _acted = taskId is { } acted ? TaskOf(acted) : null;
            Apply(from.OnExit, jobContext);
            Apply(transition.Effects, jobContext);
            _acted = null;
            CloseWork(transition.Trigger == TransitionTrigger.Joined ? "JoinFired" : "ParentMoved");
            Case.Participants = "{}";
            Case.PreviousStep = from.Code;
            Case.Step = to.Code;
            Case.StepVisit++;
            Case.StepEnteredAt = _context.Now;
            var trigger = DefinitionVocabulary.WordOf(transition.Trigger);
            Line(HistoryKind.StepChanged, line =>
            {
                line.Transition = transition.Code;
                line.FromStep = from.Code;
                line.ToStep = to.Code;
                line.TriggerKind = trigger;
                line.TaskId = taskId;
                line.CommentText = action?.Comment;
                line.ReasonCode = action?.Reason;
                line.Inputs = action is { Inputs.Count: > 0 } ? Masked(action.Inputs) : null;
            });
            Tell(FactKind.StepChanged, fact => fact with { FromStep = from.Code, ToStep = to.Code, Transition = transition.Code, Trigger = trigger });
            Enter(to);
        }

        public void Enter(Step step)
        {
            var visit = Case.StepVisit;
            Schedule(() => EnterStep(step, visit));
        }

        private void EnterStep(Step step, int visit)
        {
            if (Case.Status != CaseStatus.Running || Case.StepVisit != visit) return;
            Apply(step.OnEnter);
            switch (step.Kind)
            {
                case StepKind.End:
                    Case.Status = CaseStatus.Completed;
                    Case.Outcome = step.Outcome;
                    Case.ClosedAt = _context.Now;
                    Case.OpenSlot = null;
                    DropMessages();
                    Line(HistoryKind.CaseClosed, line => line.Details = DataValue.MapOf(("outcome", step.Outcome ?? string.Empty)).ToJson());
                    Tell(FactKind.CaseCompleted, fact => fact with { Outcome = step.Outcome });
                    CancelChildren("ParentClosed", detachedToo: true);
                    if (_work.Parent is { } parent)
                    {
                        For(parent).Arrive(this);
                    }

                    break;
                case StepKind.Task when step.Task is { } block:
                    CreateTask(step, block);
                    break;
                case StepKind.Job when step.Job is { } block:
                    CreateJob(step, block);
                    break;
                case StepKind.Fork:
                    Fork(step);
                    break;
                case StepKind.Call when step.Call is { } block:
                    Call(step, block);
                    break;
                default:
                    break;
            }

            Schedule(() => FinishEntry(step, visit));
        }

        private void FinishEntry(Step step, int visit)
        {
            if (Case.Status != CaseStatus.Running || Case.StepVisit != visit) return;

            // A timer transition without a wait of its own is the one an escalation entry moves the case by.
            foreach (var exit in _definition.ExitsOf(step.Code).Where(exit => exit.Trigger == TransitionTrigger.Timer && exit.Wait is not null))
            {
                var wait = ReadPeriod(exit.Wait) ?? throw new EngineDataException($"Timer transition '{exit.Code}' has no wait.");
                AddTimer(TimerKind.Transition, exit.Code, null, After(_context.Now, wait, exit.EffectiveBusinessTime), exit.EffectiveBusinessTime);
            }

            OfferKept();

            // Children that ended while they were entered are counted by now: the join is checked once.
            if (Case.IsOpen && Case.StepVisit == visit && step.Kind is StepKind.Fork or StepKind.Call)
            {
                JoinCheck();
            }

            // Fewer voters than a count asks for: no vote can win, so the step is left at once.
            if (Case.IsOpen && Case.StepVisit == visit && step.Task?.Multi is { } multi)
            {
                Deadlock(step, multi);
            }
        }

        // ---- children ---------------------------------------------------------------------------------------------

        /// <summary>A fork opens one child per branch, on the definition of its parent, with a copy of the parent's data.</summary>
        private void Fork(Step step)
        {
            var branches = step.Branches.OrEmpty();
            var join = step.Join ?? Join.All;
            Case.JoinExpected = join.Kind switch
            {
                JoinKind.All => branches.Count,
                JoinKind.Any => 1,
                JoinKind.Count => join.Count ?? branches.Count,
                _ => 0,
            };
            Case.JoinArrived = 0;
            foreach (var branch in branches)
            {
                Report("branches", branch.Code, null);
            }

            var pinned = _context.Of(Case);
            var arrivals = new DataMap(_arrivals).ToJson();
            Begin([.. branches.Select(branch => Spawn(step, branch.Code, pinned, branch.Start, _vars, arrivals, join.Kind == JoinKind.None))]);
        }

        /// <summary>A call opens one child on another definition; the child holds only the input of the call.</summary>
        private void Call(Step step, CallBlock block)
        {
            var name = block.EffectiveVersion.Number is { } number ? $"{block.Definition}@{number}" : block.Definition;
            if (!_context.Callable.TryGetValue(name, out var pinned))
            {
                throw new EngineDataException($"Definition '{name}' has no published version to call.", "CalledDefinitionNotLive");
            }

            if (pinned.Compiled.UsesStarter && Case.StartedBy is null)
            {
                throw new EngineDataException($"Definition '{block.Definition}' needs a person as the starter of the case.", "StarterMissing");
            }

            var scope = Scope();
            if (block.Input.OrEmpty().Any(entry => entry.Value is ReferenceValue reference && IsSensitive(reference.Path)))
            {
                throw new EngineDataException("A job input references a sensitive variable.", "ValueInvalid");
            }

            var input = block.Input.OrEmpty()
                .Select(entry => KeyValuePair.Create(entry.Key, RuleEvaluator.Resolve(entry.Value, scope)))
                .Where(entry => entry.Value is not DataNull)
                .ToOrderedMap();
            var problems = VariableRules.Check(pinned.Compiled.Document.Variables, input, whole: true);
            if (problems.Count > 0)
            {
                throw new EngineDataException($"The input of call '{step.Code}' does not fit: {string.Join(", ", problems)}.", "CallInputInvalid");
            }

            Case.JoinExpected = 1;
            Case.JoinArrived = 0;
            Report("calls", step.Code, null);
            Begin([Spawn(step, null, pinned, pinned.Compiled.Start.Code, input, "{}", detached: false)]);
        }

        private Run Spawn(Step step, string? branch, PinnedDefinition pinned, string start, OrderedMap<DataValue> vars, string arrivals, bool detached)
        {
            _budget.Charge();
            if (Case.Depth >= _context.MaxDepth)
            {
                throw new EngineDataException($"A tree of cases is at most {_context.MaxDepth} levels deep.", "TreeTooDeep");
            }

            var child = new WorkflowCase
            {
                Id = Guid.NewGuid(),
                DefinitionId = pinned.Id,
                DefinitionKey = pinned.Compiled.Key,
                DefinitionVersion = pinned.Version,
                Owner = pinned.Compiled.Owner,
                BusinessKey = Case.BusinessKey,
                Scope = Case.Scope,
                Status = CaseStatus.Running,
                Step = start,
                StepVisit = 1,
                StepEnteredAt = _context.Now,
                Priority = Case.Priority,
                Data = new DataMap(vars).ToJson(),
                Arrivals = arrivals,
                StartedBy = Case.StartedBy,
                StartedByClient = Case.StartedByClient,
                StartedAt = _context.Now,
                RootCaseId = Case.RootCaseId,
                ParentCaseId = Case.Id,
                BranchCode = branch,
                ParentStep = step.Code,
                ParentStepVisit = Case.StepVisit,
                Detached = detached,
                Depth = Case.Depth + 1,
                TreeKey = Case.CommandKey,
            };
            var work = new CaseWork(child, [], []) { IsNew = true };
            _work.Attach(work);
            return For(work);
        }

        /// <summary>
        /// Enters the children in document order. One that ends at once is counted, and the join waits until all of
        /// them are entered.
        /// </summary>
        private void Begin(List<Run> children)
        {
            _entering = true;
            foreach (var child in children)
            {
                Schedule(() =>
                {
                    child.Line(HistoryKind.CaseOpened, line => line.ToStep = child.Case.Step);
                    child.Tell(FactKind.CaseStarted, fact => fact with { ToStep = child.Case.Step });
                    child.Enter(child._definition.StepOf(child.Case.Step));
                    child.Advance();
                });
            }
            Schedule(() => _entering = false);
        }

        /// <summary>A child ended: its outcome and declared outputs are written on the parent, then the join is checked.</summary>
        private void Arrive(Run child)
        {
            var arrived = child.Case;
            if (arrived.Detached || !Case.IsOpen || Case.Step != arrived.ParentStep || Case.StepVisit != arrived.ParentStepVisit)
            {
                child.Line(HistoryKind.ArrivalDiscarded, line => line.RefId = Case.Id);
                return;
            }

            var step = _definition.StepOf(Case.Step);
            var outputs = arrived.BranchCode is { } code
                ? step.Branches.OrEmpty().FirstOrDefault(branch => branch.Code == code)?.Outputs
                : step.Call?.Outputs;
            var report = OrderedMap<DataValue>.Empty.Set("outcome", DataValue.Of(arrived.Outcome ?? string.Empty));
            foreach (var key in outputs.OrEmpty())
            {
                if (child._vars.Find(key) is { } value and not DataNull)
                {
                    report = report.Set(key, value);
                }
            }

            var name = arrived.BranchCode ?? step.Code;
            Report(arrived.BranchCode is null ? "calls" : "branches", name, report);
            Case.JoinArrived++;
            Line(HistoryKind.ArrivalCounted, line =>
            {
                line.RefId = arrived.Id;
                line.Details = DataValue.MapOf(("child", name), ("outcome", arrived.Outcome ?? string.Empty)).ToJson();
            });
            if (!_entering && JoinCheck())
            {
                Advance();
            }
        }

        /// <summary>
        /// Takes the joined transition when enough children arrived, or when a branch ended with an outcome that ends
        /// the fork early. The children still open are cancelled by the move.
        /// </summary>
        private bool JoinCheck()
        {
            var step = _definition.StepOf(Case.Step);
            if (!Case.IsOpen || step.Kind is not (StepKind.Fork or StepKind.Call))
            {
                return false;
            }

            var early = step.EndEarlyOn.OrEmpty();
            var endsEarly = early.Count > 0 && step.Branches.OrEmpty().Any(branch =>
                _arrivals.Find("branches")?.Find(branch.Code, "outcome") is DataText outcome && early.Any(word => word == outcome.Value));
            if (Case.JoinArrived < Case.JoinExpected && !endsEarly)
            {
                return false;
            }

            var joined = _definition.ExitsOf(step.Code).FirstOrDefault(exit => exit.Trigger == TransitionTrigger.Joined)
                ?? throw new EngineDataException($"Step '{step.Code}' has no 'joined' transition.", "NoEligibleTransition");
            Move(joined, null, null);
            return true;
        }

        /// <summary>Writes, or clears, what one child reported under `branches` or `calls`.</summary>
        private void Report(string root, string name, OrderedMap<DataValue>? report)
        {
            var reports = _arrivals.Find(root)?.AsMap() ?? OrderedMap<DataValue>.Empty;
            reports = report is null
                ? reports.Where(entry => entry.Key != name).ToOrderedMap()
                : reports.Set(name, new DataMap(report));
            _arrivals = _arrivals.Set(root, new DataMap(reports));
        }

        private void CancelChildren(string reason, bool detachedToo)
        {
            foreach (var child in _work.Children.Where(child => child.Case.IsOpen && (detachedToo || !child.Case.Detached)).ToList())
            {
                For(child).CancelBy(reason);
            }
        }

        /// <summary>Stops the case and everything under it. A case stopped from above reports nothing to its parent.</summary>
        public void CancelBy(string reason)
        {
            var pending = new Stack<Action>();
            void Visit(Run node)
            {
                pending.Push(() => node.FinishCancellation(reason));
                ScheduleChildren(node, detached: true);
                pending.Push(() => node.CloseLocalWork("CaseClosed"));
                ScheduleChildren(node, detached: false);
            }

            void ScheduleChildren(Run node, bool detached)
            {
                foreach (var child in node._work.Children.AsEnumerable().Reverse())
                {
                    if (child.Case.IsOpen && child.Case.Detached == detached)
                        pending.Push(() => Visit(node.For(child)));
                }
            }

            Visit(this);
            while (pending.TryPop(out var next)) next();
        }

        private void FinishCancellation(string reason)
        {
            DropMessages();
            Case.Status = CaseStatus.Cancelled;
            Case.ClosedAt = _context.Now;
            Case.OpenSlot = null;
            Line(HistoryKind.CaseCancelled, line => line.CommentText = reason);
            Tell(FactKind.CaseCancelled, fact => fact with { Reason = reason });
        }

        private void AddTimer(TimerKind kind, string reference, Guid? taskId, DateTime dueAt, bool business = false) =>
            _work.Add(new WorkTimer
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                TaskId = taskId,
                Kind = kind,
                Ref = reference,
                StepVisit = Case.StepVisit,
                DueAt = dueAt,
                BusinessTime = business,
                Status = TimerStatus.Pending,
                CreatedAt = _context.Now,
            });

        /// <summary>The calendar the case's deadlines in business time are counted on.</summary>
        private WorkCalendar Calendar => _context.Calendars.GetValueOrDefault(Case.DefinitionId) ?? WorkCalendar.Always;

        /// <summary>A moment this far from another: on the clock, or in working hours on the case's calendar.</summary>
        private DateTime After(DateTime from, IsoPeriod period, bool business) =>
            !business ? from + period.Total : Calendar.AddPeriod(from, period)
                ?? throw new EngineDataException("No working date is available for the deadline.", "DeadlineUnresolved");

        private DateTime After(DateTime from, TimeSpan period, bool business) =>
            !business
                ? from + period
                : Calendar.Add(from, period)
                    ?? throw new EngineDataException("The calendar of the case has no working time to count a deadline on.", "DeadlineUnresolved");

        // ---- messages ---------------------------------------------------------------------------------------------

        /// <summary>
        /// The case takes its first message transition of this name whose condition holds; false when the step does
        /// not wait for the message. While the transition is taken, `message.*` reads the payload.
        /// </summary>
        public bool Receive(string name, Guid messageId, DataValue payload, KeptMessage? kept)
        {
            var previous = _message;
            _message = payload;
            try
            {
                var scope = Scope();
                var transition = _definition.ExitsOf(Case.Step)
                    .FirstOrDefault(exit => exit.Trigger == TransitionTrigger.Message && exit.Message == name && RuleEvaluator.Holds(exit.Condition, scope));
                if (transition is null)
                {
                    return false;
                }

                if (kept is not null)
                {
                    _budget.Charge();
                    _work.Root.Remove(kept);
                }

                Line(HistoryKind.MessageApplied, line =>
                {
                    line.Transition = transition.Code;
                    line.RefId = messageId;
                    line.Details = DataValue.MapOf(("name", name)).ToJson();
                });
                Move(transition, null, null);
                return true;
            }
            finally
            {
                _message = previous;
            }
        }

        public void Keep(IncomingMessage message, MessageDeclaration declaration, Guid? deferredFor = null)
        {
            _work.Add(new KeptMessage
            {
                Id = Guid.NewGuid(),
                MessageId = message.MessageId,
                Name = message.Name,
                CaseId = Case.Id,
                DefinitionKey = Case.DefinitionKey,
                Scope = Case.Scope,
                BusinessKey = Case.BusinessKey,
                Payload = message.Payload.ToJson(),
                ReceivedAt = _context.Now,
                DeferredForCaseId = deferredFor,
                ExpiresAt = deferredFor.HasValue ? DateTime.MaxValue : _context.Now + (Period(declaration.KeepFor) ?? _context.KeepMessagesFor),
            });
            Line(HistoryKind.MessageKept, line =>
            {
                line.RefId = message.MessageId;
                line.Details = DataValue.MapOf(("name", message.Name)).ToJson();
            });
        }

        /// <summary>Offers the kept messages to the current step, oldest first; an expired one is dropped.</summary>
        public void OfferKept()
        {
            // The root keeps the messages of the whole tree; any of its cases may be the one that waits for one.
            var holder = _work.Root;
            if (Suspended)
            {
                return;
            }

            foreach (var kept in holder.Messages.Where(message => message.DeferredForCaseId == null || message.DeferredForCaseId == Case.Id)
                .OrderBy(message => message.ReceivedAt).ThenBy(message => message.Id).ToList())
            {
                if (!Case.IsOpen)
                {
                    return;
                }

                if (kept.ExpiresAt <= _context.Now)
                {
                    holder.Remove(kept);
                }
                else if (Problems(_definition, new IncomingMessage(kept.MessageId, kept.Name, DataValue.Parse(kept.Payload)), out _).Length == 0
                    && Receive(kept.Name, kept.MessageId, DataValue.Parse(kept.Payload), kept))
                {
                    // The case moved; the step it entered was offered the rest.
                    return;
                }
            }
        }

        /// <summary>A closed case keeps no message.</summary>
        public void DropMessages()
        {
            foreach (var kept in _work.Messages.ToList())
            {
                _work.Remove(kept);
            }
        }

        /// <summary>Cancels the open tasks, jobs and timers of the case: the step that made them is being left.</summary>
        public void CloseWork(string childReason = "ParentMoved", string resolution = "StepLeft")
        {
            CancelChildren(childReason, detachedToo: false);
            CloseLocalWork(resolution);
        }

        private void CloseLocalWork(string resolution)
        {
            foreach (var incident in _work.Incidents.Where(known => known.IsOpen).ToList())
            {
                Settle(incident, resolution);
            }

            foreach (var timer in _work.Timers.Where(timer => timer.Status is TimerStatus.Pending or TimerStatus.Held or TimerStatus.Failed))
            {
                timer.Status = TimerStatus.Cancelled;
                timer.Version++;
            }

            foreach (var task in _work.Tasks.Where(task => task.IsOpen))
            {
                task.Status = WorkTaskStatus.Cancelled;
                task.Version++;
                Tell(FactKind.TaskCancelled, fact => fact with { Task = task });
            }

            foreach (var job in _work.Jobs.Where(job => job.IsOpen))
            {
                job.Status = WorkJobStatus.Cancelled;
                job.Version++;
                Tell(FactKind.JobCancelled, fact => fact with { Job = job });
            }
        }

        private void CreateTask(Step step, TaskBlock block)
        {
            if (block.Multi is { } multi && block.Actors is { } voters && People(voters, members: multi.Mode == MultiMode.Parallel) is { Count: > 0 } people)
            {
                // One task per voter, held by that person. A sequential step gives out one task at a time.
                var issued = multi.Mode == MultiMode.Sequential ? 1 : people.Count;
                SaveBallot(people, issued, OrderedMap<DataValue>.Empty);
                foreach (var person in people.Take(issued))
                {
                    Assign(AddTask(step, block, [(CandidateKind.User, person.ToString("D"))]), person, HistoryKind.TaskAllocated, "Allocated");
                }

                return;
            }

            // One task. A multi-person step whose rule names nobody falls back to it too: completing it is no vote.
            var queue = _context.QueueFor(Case, block.Queue);
            var candidates = Candidates(block.Multi is null ? block.Actors ?? queue?.Audience : block.Fallback);
            if (candidates.Count == 0)
            {
                candidates = Candidates(block.Fallback);
            }

            var task = AddTask(step, block, candidates);
            var assignment = block.EffectiveAssignment(queue is { IsPush: true });
            Guid? holder = assignment switch
            {
                TaskAssignment.Starter => Case.StartedBy,
                TaskAssignment.Direct when candidates is [(CandidateKind.User, var only)] => Guid.Parse(only),
                // The person who did the earlier work gets this one too, unless the queue says they hold enough.
                TaskAssignment.Retain when Retained(block) is { } last && Admits(task, last) => last,
                _ => null,
            };
            if (holder is { } single && !_context.AbsentSince.ContainsKey(single) && Admits(task, single) && !Barred(single))
            {
                Assign(task, single, HistoryKind.TaskAllocated, assignment == TaskAssignment.Retain ? "Retained" : "Allocated");
            }
            else if (queue is { IsPush: true } && assignment != TaskAssignment.Offer)
            {
                // Nobody free leaves the task Ready: the distribution round gives it out when someone is.
                task.AwaitsAllocation = true;
                Distribute(task);
            }
            else if (candidates.Count == 0)
            {
                Raise(IncidentKind.NobodyResolved, null, task.Id, null);
            }
        }

        /// <summary>Gives a waiting task to the person its queue's strategy picks; false when nobody is free.</summary>
        public TimeSpan Duration(DurationSpec spec) => Period(spec) ?? throw new EngineDataException("Missing absence grace.", "DeadlineUnresolved");

        public void Release(WorkTask task, Guid previous, string cause)
        {
            task.Status = WorkTaskStatus.Ready;
            task.Assignee = null;
            task.AssignedAt = null;
            task.DelegatedBy = null;
            task.Version++;
            task.AwaitsAllocation = _context.QueueFor(Case, task.QueueCode) is { IsPush: true };
            Line(HistoryKind.TaskReleased, line => { line.TaskId = task.Id; line.Subject = previous; line.ReasonCode = cause; });
            Tell(FactKind.TaskReleased, fact => fact with { Task = task, Subject = previous, Cause = cause });
        }

        public bool Distribute(WorkTask task)
        {
            if (_definition.FindStep(task.Step)?.Task is not { } block || _context.QueueFor(Case, task.QueueCode) is not { IsPush: true } queue)
            {
                return false;
            }

            var people = People(block.Actors ?? queue.Audience, task, members: true);
            people.RemoveAll(person => _context.AbsentSince.ContainsKey(person) || Barred(person));
            if (people.Count == 0 && block.Fallback is { } fallback)
            {
                people = People(fallback, task, members: true);
                people.RemoveAll(person => _context.AbsentSince.ContainsKey(person) || Barred(person));
            }
            if (Distribution.Choose(queue.EffectiveDistribution, people, Loads(queue.Code), queue.CapacityPerPerson) is not { } chosen)
            {
                return false;
            }

            Assign(task, chosen, HistoryKind.TaskAllocated, "Distributed");
            return true;
        }

        /// <summary>False when the task's queue limits what a person holds and this person holds that many.</summary>
        public bool Admits(WorkTask task, Guid person) =>
            _context.QueueFor(Case, task.QueueCode) is not { CapacityPerPerson: { } limit } queue
            || Loads(queue.Code).GetValueOrDefault(person).Held < limit;

        /// <summary>
        /// What each person has of a queue: what the store knew when the command began, and what this command has
        /// given out since, in this case and in the others of its tree.
        /// </summary>
        private Dictionary<Guid, QueueLoad> Loads(string queueCode)
        {
            var loads = _context.Workload.GetValueOrDefault(Distribution.QueueKey(Case.DefinitionId, queueCode)) is { } stored
                ? new Dictionary<Guid, QueueLoad>(stored)
                : [];
            var scope = _context.DefinitionScopes.GetValueOrDefault(Case.DefinitionId);
            foreach (var member in _work.Root.Tree().Where(m => m.Case.DefinitionKey == Case.DefinitionKey &&
                _context.DefinitionScopes.GetValueOrDefault(m.Case.DefinitionId) == scope))
            {
                foreach (var task in member.Tasks.Where(t => t.QueueCode == queueCode))
                {
                    var previous = member.StoredHolder(task.Id);
                    var current = task.Status == WorkTaskStatus.Reserved ? task.Assignee : null;
                    if (previous == current) continue;
                    if (previous is { } old)
                    {
                        var load = loads.GetValueOrDefault(old);
                        loads[old] = load with { Held = Math.Max(0, load.Held - 1) };
                    }
                    if (current is { } holder)
                    {
                        var load = loads.GetValueOrDefault(holder);
                        loads[holder] = new QueueLoad(load.Held + 1, _context.Now);
                    }
                }
            }

            return loads;
        }

        /// <summary>
        /// The person a <c>retain</c> task goes to: the last one who acted in the step it names, in this case or in
        /// another of its tree; with no step named, the last one who acted in this case or in the root.
        /// </summary>
        private Guid? Retained(TaskBlock block)
        {
            var key = block.RetainFrom ?? LastActor;
            foreach (var member in _work.Root.Tree())
            {
                if (DataValue.Parse(member.Case.StepActors).Find(key)?.AsList() is { Count: > 0 } people
                    && people[^1] is DataText text
                    && Guid.TryParse(text.Value, out var person))
                {
                    return person;
                }
            }

            // Multiple legacy ledgers contain no cross-case action sequence. Re-offer if they disagree.
            var previous = _work.Root.ArchivedActorLedgers.Select(ledger => ledger.Find(key)?.AsList()?.LastOrDefault())
                .OfType<DataText>().Select(value => value.Value).Distinct(StringComparer.Ordinal).Take(2).ToList();
            return previous.Count == 1 && Guid.TryParse(previous[0], out var retained) ? retained : null;
        }

        /// <summary>One task of the step with its candidates, its due time and the timers of its escalation chain.</summary>
        private WorkTask AddTask(Step step, TaskBlock block, List<(CandidateKind Kind, string Value)> candidates)
        {
            var task = new WorkTask
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                DefinitionKey = Case.DefinitionKey,
                Step = step.Code,
                StepVisit = Case.StepVisit,
                TitleEn = Render(block.Title.En),
                TitleAr = Render(block.Title.Ar),
                QueueCode = block.Queue,
                Status = WorkTaskStatus.Ready,
                HolderOnly = block.EffectiveHolderOnly,
                DueAt = Due(block),
                Priority = Case.Priority,
                CreatedAt = _context.Now,
            };
            foreach (var (kind, value) in candidates)
            {
                task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value });
            }

            _work.Add(task);
            Tell(FactKind.TaskCreated, fact => fact with { Task = task });
            if (task.DueAt is { } due)
            {
                var business = block.EffectiveBusinessTime;
                AddTimer(TimerKind.TaskDue, task.Id.ToString("D"), task.Id, due, business);
                var chain = block.Escalation.OrEmpty();
                for (var entry = 0; entry < chain.Count; entry++)
                {
                    AddTimer(TimerKind.Escalation, entry.ToString(CultureInfo.InvariantCulture), task.Id, After(due, Offset(chain[entry].After), business), business);
                }
            }

            return task;
        }

        /// <summary>An escalation entry's distance from the due time: zero, or negative for a reminder before the task is due.</summary>
        private IsoPeriod Offset(DurationSpec spec) => spec switch
        {
            LiteralDuration literal => literal.Period,
            ReferenceDuration reference when RuleEvaluator.Read(reference.Path, Scope()) is DataText text && IsoPeriod.TryParse(text.Value, out var period) => period,
            SettingDuration setting when Setting(setting.Key) is DataText written && IsoPeriod.TryParse(written.Value, out var set) => set,
            _ => throw new EngineDataException("The 'after' of an escalation entry is not a duration.", "DeadlineUnresolved"),
        };

        public void Assign(WorkTask task, Guid person, HistoryKind kind, string cause)
        {
            task.AwaitsAllocation = false;
            task.Status = WorkTaskStatus.Reserved;
            task.Assignee = person;
            task.AssignedAt = _context.Now;
            task.Version++;
            Line(kind, line =>
            {
                line.TaskId = task.Id;
                line.Subject = person;
            });
            Tell(FactKind.TaskAssigned, fact => fact with { Task = task, Subject = person, Cause = cause });
            foreach (var incident in _work.Incidents.Where(known => known.IsOpen && known.Kind == IncidentKind.NobodyResolved && known.RefId == task.Id).ToList())
            {
                Settle(incident, "Repaired");
            }
        }

        private void CreateJob(Step step, JobBlock block)
        {
            var scope = Scope();
            if (block.Input.OrEmpty().Any(entry => entry.Value is ReferenceValue reference && IsSensitive(reference.Path)))
            {
                throw new EngineDataException("A job input references a sensitive variable.", "ValueInvalid");
            }

            var input = block.Input.OrEmpty()
                .Select(entry => KeyValuePair.Create(entry.Key, RuleEvaluator.Resolve(entry.Value, scope)))
                .ToOrderedMap();
            var job = new WorkJob
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                Step = step.Code,
                StepVisit = Case.StepVisit,
                JobType = block.Type,
                Input = new DataMap(input).ToJson(),
                Status = WorkJobStatus.Ready,
                Attempt = 1,
                RetriesLeft = block.Retries ?? _context.JobRetries,
                CreatedAt = _context.Now,
            };
            _work.Add(job);
            Offer(job);
        }

        private DateTime? Due(TaskBlock block) =>
            ReadPeriod(block.Sla) is { } period
                ? After(block.EffectiveSlaFrom == SlaFrom.CaseStart ? Case.StartedAt : _context.Now, period, block.EffectiveBusinessTime)
                : null;

        /// <summary>The value of a setting as the definition of the case reads it: for its owner, at the scope of the tree.</summary>
        private DataValue? Setting(string key) =>
            _context.Settings.GetValueOrDefault(Case.DefinitionId)?.GetValueOrDefault(key);

        /// <summary>A duration as written, as a field holds it, or as a setting gives it; none when nothing is written.</summary>
        private TimeSpan? Period(DurationSpec? spec) => ReadPeriod(spec)?.Total;

        private IsoPeriod? ReadPeriod(DurationSpec? spec)
        {
            switch (spec)
            {
                case SettingDuration setting:
                    if (Setting(setting.Key) is DataText written && IsoPeriod.TryParse(written.Value, out var set) && !set.IsNegative && !set.IsZero)
                    {
                        return set;
                    }

                    throw new EngineDataException($"Setting '{setting.Key}' is not a duration.", "DeadlineUnresolved");
                case LiteralDuration literal:
                    return literal.Period;
                case ReferenceDuration reference:
                    if (RuleEvaluator.Read(reference.Path, Scope()) is DataText text && IsoPeriod.TryParse(text.Value, out var period) && !period.IsNegative && !period.IsZero)
                    {
                        return period;
                    }

                    throw new EngineDataException($"'{reference.Path}' is not a duration.", "DeadlineUnresolved");
                default:
                    return null;
            }
        }

        /// <summary>A variable of the case that is sensitive, read directly or as one of its branches hands it back.</summary>
        private bool IsSensitive(FieldPath path) => path switch
        {
            { Root: FieldRoot.Vars, First: { } key } => _definition.FindVariable(key) is { EffectiveSensitive: true },
            { Root: FieldRoot.Branches, Segments: { Count: >= 2 } segments } => _definition.FindVariable(segments[1]) is { EffectiveSensitive: true },
            _ => false,
        };

        private string Render(string text)
        {
            if (!TitleTemplate.TryParse(text, out var template))
            {
                return text;
            }

            var scope = Scope();
            var title = string.Concat(template.Parts.Select(part => part switch
            {
                TitleText plain => plain.Text,
                TitlePlaceholder placeholder when IsSensitive(placeholder.Path) => string.Empty,
                TitlePlaceholder placeholder => RuleEvaluator.Read(placeholder.Path, scope) switch
                {
                    DataText value => value.Value,
                    null => string.Empty,
                    var other => other.ToJson(),
                },
                _ => string.Empty,
            }));
            if (title.Length > 2000) throw new EngineDataException("The rendered task title exceeds 2000 characters.", "ValueInvalid");
            return title;
        }

        // ---- data -----------------------------------------------------------------------------------------------

        public void Set(string key, DataValue value)
        {
            var declaration = _definition.FindVariable(key);
            if (declaration is null || !VariableRules.Fits(declaration, value))
            {
                throw new EngineDataException($"The value for variable '{key}' does not fit its declaration.");
            }

            _vars = _vars.Set(key, value);
        }

        public void Take(OrderedMap<DataValue> values)
        {
            foreach (var entry in values)
            {
                Set(entry.Key, entry.Value);
            }
        }

        /// <summary>The inputs as JSON for history, with the values of sensitive variables hidden.</summary>
        public string Masked(OrderedMap<DataValue> values) =>
            new DataMap(values
                .Select(entry => KeyValuePair.Create(entry.Key, _definition.FindVariable(entry.Key) is { EffectiveSensitive: true } ? DataValue.Of("***") : entry.Value))
                .ToOrderedMap()).ToJson();

        private void Apply(ValueList<Effect>? effects, DataValue? jobContext = null)
        {
            foreach (var effect in effects.OrEmpty())
            {
                var scope = Scope(jobContext);
                switch (effect)
                {
                    case SetVariablesEffect set:
                        foreach (var entry in set.Set)
                        {
                            // The publication refuses this copy (WF013); for a version published before that rule this is the last door.
                            if (entry.Value is ReferenceValue copied && IsSensitive(copied.Path) && _definition.FindVariable(entry.Key) is not { EffectiveSensitive: true })
                            {
                                throw new EngineDataException($"A sensitive value is not copied into the variable '{entry.Key}'.", "SensitiveProjection");
                            }

                            Set(entry.Key, RuleEvaluator.Resolve(entry.Value, scope));
                        }

                        break;
                    case IncrementEffect increment:
                        var current = _vars.Find(increment.Variable) switch
                        {
                            DataNumber number => number.Value,
                            null or DataNull => 0m,
                            _ => throw new EngineDataException($"Variable '{increment.Variable}' is not a number."),
                        };
                        Set(increment.Variable, DataValue.Of(current + increment.EffectiveBy));
                        break;
                    case DecideEffect decide:
                        var table = _definition.FindDecision(decide.Decision)
                            ?? throw new EngineDataException($"Decision '{decide.Decision}' is not declared.");
                        Set(decide.Into, new DataMap(RuleEvaluator.Decide(table, scope)));
                        break;
                    case SetPriorityEffect priority:
                        Case.Priority = RuleEvaluator.Resolve(priority.Value, scope) is DataNumber level
                            ? (int)Math.Clamp(level.Value, 1m, 9m)
                            : throw new EngineDataException("A priority is a number.");
                        break;
                    case RaiseSignalEffect signal:
                        if (signal.Payload.Any(entry => entry.Value is ReferenceValue reference && IsSensitive(reference.Path)))
                        {
                            throw new EngineDataException("A signal cannot contain a sensitive variable.", "SensitiveProjection");
                        }

                        var payload = signal.Payload
                            .Select(entry => KeyValuePair.Create(entry.Key, RuleEvaluator.Resolve(entry.Value, scope)))
                            .ToOrderedMap();
                        Tell(FactKind.SignalRaised, fact => fact with { SignalType = signal.Type, PayloadJson = new DataMap(payload).ToJson() });
                        break;
                    case NotifyEffect notify:
                        var about = _acted;
                        var recipients = People(notify.To, about, members: true);
                        if (recipients.Count > 0)
                        {
                            Tell(FactKind.NotificationRequested, fact => fact with { Task = about, Template = notify.Template, Recipients = recipients });
                        }

                        break;
                    default:
                        break;
                }
            }
        }

        // ---- people ---------------------------------------------------------------------------------------------

        // ---- votes ----------------------------------------------------------------------------------------------

        /// <summary>The voters of this visit in order, how many of them got their task, and the votes per transition.</summary>
        private (List<Guid> People, int Issued, OrderedMap<DataValue> Votes) Ballot()
        {
            var stored = DataValue.Parse(Case.Participants);
            List<Guid> people = [.. (stored.Find("people")?.AsList()).OrEmpty().OfType<DataText>().Select(text => Guid.Parse(text.Value))];
            return (people, stored.Find("issued") is DataNumber issued ? (int)issued.Value : 0, stored.Find("votes")?.AsMap() ?? OrderedMap<DataValue>.Empty);
        }

        private void SaveBallot(List<Guid> people, int issued, OrderedMap<DataValue> votes) =>
            Case.Participants = DataValue.MapOf(
                ("people", DataValue.ListOf(people.Select(person => DataValue.Of(person.ToString("D"))))),
                ("issued", DataValue.Of((decimal)issued)),
                ("votes", new DataMap(votes))).ToJson();

        private static int Votes(OrderedMap<DataValue> votes, string code) => votes.Find(code) is DataNumber number ? (int)number.Value : 0;

        private static int Needed(CompletionRule rule, int voters) => rule.Kind switch
        {
            CompletionKind.Any => 1,
            CompletionKind.Count => rule.Count ?? 1,
            _ => voters,
        };

        /// <summary>The voting rule of the step, while the case stands at a multi-person step that has its voters.</summary>
        public MultiBlock? Voting() =>
            _definition.StepOf(Case.Step).Task?.Multi is { } multi && Ballot().People.Count > 0 ? multi : null;

        /// <summary>
        /// One person's vote: it closes that person's task. The vote that meets the rule of its transition moves the
        /// case and is the only one whose inputs change the variables; any other is recorded, and the step is left by
        /// its deadlock transition once no rule can be met any more.
        /// </summary>
        public Result Vote(WorkTask task, Transition transition, MultiBlock multi, Actor actor, ManualAction action)
        {
            var step = _definition.StepOf(Case.Step);
            var block = step.Task ?? throw new EngineDataException($"Step '{step.Code}' has no task.");
            var (people, issued, votes) = Ballot();
            if (_work.Tasks.Any(other => other.StepVisit == task.StepVisit && other.CompletedBy == actor.Id))
            {
                return Result.Failure(WorkflowErrors.Action.NotPermitted);
            }

            task.Status = WorkTaskStatus.Completed;
            task.Outcome = transition.Code;
            task.CompletedBy = actor.Id;
            task.CompletedAt = _context.Now;
            task.Assignee ??= actor.Id;
            task.Inputs = action.Inputs.Count > 0 ? Masked(action.Inputs) : null;
            task.Version++;
            foreach (var timer in _work.Timers.Where(timer => timer.IsPending && timer.TaskId == task.Id))
            {
                timer.Status = TimerStatus.Cancelled;
                timer.Version++;
            }

            Tell(FactKind.TaskCompleted, fact => fact with { Task = task, Subject = actor.Id, Outcome = transition.Code });
            Remember(actor);
            votes = votes.Set(transition.Code, DataValue.Of((decimal)(Votes(votes, transition.Code) + 1)));
            SaveBallot(people, issued, votes);

            if (Votes(votes, transition.Code) >= Needed(multi.Completion.Find(transition.Code) ?? CompletionRule.Any, people.Count))
            {
                Take(action.Inputs);
                Move(transition, task.Id, action);
                Advance();
                return Result.Success();
            }

            Line(HistoryKind.VoteRecorded, line =>
            {
                line.Transition = transition.Code;
                line.TaskId = task.Id;
                line.Subject = actor.Id;
                line.CommentText = action.Comment;
                line.ReasonCode = action.Reason;
            });
            if (Deadlock(step, multi))
            {
                Advance();
            }
            else if (multi.Mode == MultiMode.Sequential && issued < people.Count)
            {
                var next = people[issued];
                SaveBallot(people, issued + 1, votes);
                Assign(AddTask(step, block, [(CandidateKind.User, next.ToString("D"))]), next, HistoryKind.TaskAllocated, "Allocated");
            }

            return Result.Success();
        }

        /// <summary>
        /// Leaves the step by its deadlock transition when no transition can still get the votes its rule asks for:
        /// the votes it has plus the people who have not voted are fewer than it needs.
        /// </summary>
        private bool Deadlock(Step step, MultiBlock multi)
        {
            var (people, _, votes) = Ballot();
            if (people.Count == 0)
            {
                return false;
            }

            var left = people.Count - multi.Completion.Sum(rule => Votes(votes, rule.Key));
            if (multi.Completion.Any(rule => Votes(votes, rule.Key) + left >= Needed(rule.Value, people.Count)))
            {
                return false;
            }

            var deadlock = _definition.ExitsOf(step.Code).FirstOrDefault(exit => exit.Trigger == TransitionTrigger.Deadlock)
                ?? throw new EngineDataException($"No vote of step '{step.Code}' can win any more, and the step has no 'deadlock' transition.", "NoEligibleTransition");
            Move(deadlock, null, null);
            return true;
        }

        // ---- escalation, delegation ---------------------------------------------------------------------------------

        /// <summary>One entry of the escalation chain of a task fires: a notification, new candidates, or a move.</summary>
        public Result Escalate(WorkTask task, WorkTimer timer)
        {
            var step = _definition.StepOf(Case.Step);
            var chain = (step.Task?.Escalation).OrEmpty();
            if (!int.TryParse(timer.Ref, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= chain.Count)
            {
                throw new EngineDataException($"Step '{step.Code}' has no escalation entry '{timer.Ref}'.");
            }

            var entry = chain[index];
            var word = DefinitionVocabulary.WordOf(entry.Action);

            // An entry that reaches nobody, or whose move does not hold, is written down and does nothing.
            void Skipped() => Line(HistoryKind.TimerSkipped, line =>
            {
                line.TaskId = task.Id;
                line.RefId = timer.Id;
            });

            void Escalated()
            {
                Line(HistoryKind.TaskEscalated, line =>
                {
                    line.TaskId = task.Id;
                    line.RefId = timer.Id;
                    line.Details = DataValue.MapOf(("entry", DataValue.Of((decimal)index)), ("action", DataValue.Of(word))).ToJson();
                });
                Tell(FactKind.TaskEscalated, fact => fact with { Task = task, Entry = index, Action = word });
            }

            switch (entry.Action)
            {
                case EscalationAction.Notify:
                    var recipients = entry.To is { } to ? People(to, task, members: true) : [];
                    if (recipients.Count == 0 || entry.Template is not { } template)
                    {
                        Skipped();
                        break;
                    }

                    Escalated();
                    Tell(FactKind.NotificationRequested, fact => fact with { Task = task, Template = template, Recipients = recipients });
                    break;

                case EscalationAction.Reassign:
                    // The voters of the visit keep their own votes: none of them takes the task of another.
                    var voters = Ballot().People;
                    var candidates = Candidates(entry.To, task);
                    candidates.RemoveAll(candidate => candidate.Kind == CandidateKind.User && voters.Contains(Guid.Parse(candidate.Value)));
                    if (candidates.Count == 0)
                    {
                        Skipped();
                        break;
                    }

                    var previous = task.Assignee;
                    foreach (var gone in task.Candidates.Where(old => !candidates.Contains((old.Kind, old.Value))).ToList())
                    {
                        task.Candidates.Remove(gone);
                    }

                    foreach (var (kind, value) in candidates.Where(added => !task.Candidates.Any(old => old.Kind == added.Kind && old.Value == added.Value)).ToList())
                    {
                        task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value });
                    }

                    task.Status = WorkTaskStatus.Ready;
                    task.Assignee = null;
                    task.AssignedAt = null;
                    task.DelegatedBy = null;
                    task.Version++;
                    Escalated();
                    if (candidates is [(CandidateKind.User, var only)] && Admits(task, Guid.Parse(only)))
                    {
                        Hand(task, Guid.Parse(only), HistoryKind.TaskReassigned, "Reassigned", null);
                    }
                    else
                    {
                        Line(HistoryKind.TaskReassigned, line => line.TaskId = task.Id);
                        if (previous is { } holder)
                        {
                            Tell(FactKind.TaskReleased, fact => fact with { Task = task, Subject = holder, Cause = "Reassigned" });
                        }
                    }

                    break;

                default:
                    var transition = (entry.Transition is { } code ? _definition.FindTransition(Case.Step, code) : null)
                        ?? throw new EngineDataException($"Step '{step.Code}' has no transition '{entry.Transition}' to escalate to.");
                    if (!RuleEvaluator.Holds(transition.Condition, Scope()))
                    {
                        Skipped();
                        break;
                    }

                    Escalated();
                    Move(transition, null, null);
                    Advance();
                    break;
            }

            return Result.Success();
        }

        /// <summary>
        /// A person a task of this step cannot be handed to: a voter of the visit, who has a vote of their own, or a
        /// person the step refuses every one of its task actions (the starter, an earlier actor).
        /// </summary>
        public bool Barred(Guid person)
        {
            if (Ballot().People.Contains(person))
            {
                return true;
            }

            var actions = _definition.ExitsOf(Case.Step).Where(exit => exit.IsTaskAction).ToList();
            var id = DataValue.Of(person.ToString("D"));
            return actions.Count > 0 && actions.All(exit => exit.Rights is { } rights
                && ((rights.EffectiveNotStarter && Case.StartedBy == person)
                    || rights.NotActorOf.OrEmpty().Any(step => ActedOn(step, id))));
        }

        /// <summary>Gives the task to a person, who holds it and is one of its candidates from then on.</summary>
        public void Hand(WorkTask task, Guid person, HistoryKind kind, string cause, string? note)
        {
            var previousHolder = task.Assignee;
            var value = person.ToString("D");
            if (!task.Candidates.Any(candidate => candidate.Kind == CandidateKind.User && candidate.Value == value))
            {
                task.Candidates.Add(new TaskCandidate { Kind = CandidateKind.User, Value = value });
            }

            task.Status = WorkTaskStatus.Reserved;
            task.Assignee = person;
            task.AssignedAt = _context.Now;
            task.Version++;
            Line(kind, line =>
            {
                line.TaskId = task.Id;
                line.Subject = person;
                line.CommentText = note;
            });
            Tell(FactKind.TaskAssigned, fact => fact with { Task = task, Subject = person, PreviousHolder = previousHolder, Cause = cause });
            foreach (var incident in _work.Incidents.Where(known => known.IsOpen && known.Kind == IncidentKind.NobodyResolved && known.RefId == task.Id).ToList())
            {
                Settle(incident, "Repaired");
            }
        }

        // ---- jobs -----------------------------------------------------------------------------------------------

        private static string RefOf(WorkJob job) => job.Id.ToString("D") + ":" + job.Attempt.ToString(CultureInfo.InvariantCulture);

        private JobBlock BlockOf(WorkJob job) =>
            _definition.StepOf(job.Step).Job ?? throw new EngineDataException($"Step '{job.Step}' has no job.");

        private void CancelTimersOf(WorkJob job)
        {
            var prefix = job.Id.ToString("D") + ":";
            foreach (var timer in _work.Timers.Where(timer => (timer.IsPending || timer.IsHeld) && timer.Ref.StartsWith(prefix, StringComparison.Ordinal)))
            {
                timer.Status = TimerStatus.Cancelled;
                timer.Version++;
            }
        }

        /// <summary>Offers the current attempt of a job: it is Ready, announced, and bounded by its timeout.</summary>
        private void Offer(WorkJob job)
        {
            job.Status = WorkJobStatus.Ready;
            job.NextAttemptAt = null;
            job.LeaseOwner = null;
            job.LeaseToken = null;
            job.LeaseUntil = null;
            job.DeadlineAt = _context.Now + (Period(BlockOf(job).Timeout) ?? _context.JobTimeout);
            job.Version++;
            AddTimer(TimerKind.JobTimeout, RefOf(job), null, job.DeadlineAt);
            Tell(FactKind.JobCreated, fact => fact with { Job = job });
        }

        /// <summary>The job is done: its result goes into its variable and the case takes its 'jobCompleted' transition.</summary>
        public void Finish(WorkJob job, DataValue result)
        {
            if (BlockOf(job).ResultInto is { } variable)
            {
                Set(variable, result);
            }

            job.Status = WorkJobStatus.Completed;
            job.Result = result.ToJson();
            job.Parked = null;
            job.CompletedAt = _context.Now;
            job.Version++;
            foreach (var incident in _work.Incidents.Where(known => known.IsOpen && known.Kind == IncidentKind.JobRetriesExhausted && known.RefId == job.Id).ToList())
            {
                Settle(incident, "Repaired");
            }

            var jobContext = DataValue.MapOf(("result", result));
            var transition = _definition.ExitsOf(job.Step)
                .FirstOrDefault(exit => exit.Trigger == TransitionTrigger.JobCompleted && RuleEvaluator.Holds(exit.Condition, Scope(jobContext)))
                ?? throw new EngineDataException($"No 'jobCompleted' transition of step '{job.Step}' holds.", "NoEligibleTransition");
            Move(transition, null, null, jobContext);
            Advance();
        }

        /// <summary>An attempt failed: a transition takes the failure, another attempt is planned, or the job stops as an incident.</summary>
        public void Fail(WorkJob job, string errorCode, string? message, bool retry)
        {
            job.ErrorCode = errorCode;
            job.LastError = message is { Length: > 2000 } ? message[..2000] : message;
            job.Parked = null;
            job.Version++;
            Line(HistoryKind.JobAttemptFailed, line =>
            {
                line.RefId = job.Id;
                line.Details = DataValue.MapOf(("attempt", job.Attempt), ("errorCode", errorCode)).ToJson();
            });
            var jobContext = DataValue.MapOf(("errorCode", errorCode));
            var scope = Scope(jobContext);
            var exits = _definition.ExitsOf(job.Step).Where(exit => exit.Trigger == TransitionTrigger.JobFailed && RuleEvaluator.Holds(exit.Condition, scope)).ToList();
            var named = exits.FirstOrDefault(exit => exit.ErrorCode == errorCode);
            if (named is null && retry && job.RetriesLeft > 0)
            {
                // The wait doubles with every failed attempt, up to a ceiling.
                CancelTimersOf(job);
                var wait = (Period(BlockOf(job).Backoff) ?? _context.JobBackoff) * Math.Pow(2, Math.Min(job.Attempt - 1, 20));
                job.Status = WorkJobStatus.Waiting;
                job.RetriesLeft--;
                job.Attempt++;
                job.LeaseOwner = null;
                job.LeaseToken = null;
                job.LeaseUntil = null;
                job.NextAttemptAt = _context.Now + (wait < _context.JobMaxBackoff ? wait : _context.JobMaxBackoff);
                AddTimer(TimerKind.JobRetry, RefOf(job), null, job.NextAttemptAt.Value);
                return;
            }

            if ((named ?? exits.FirstOrDefault(exit => exit.ErrorCode is null)) is { } transition)
            {
                job.Status = WorkJobStatus.Failed;
                job.CompletedAt = _context.Now;
                Move(transition, null, null, jobContext);
                Advance();
                return;
            }

            CancelTimersOf(job);
            job.Status = WorkJobStatus.Incident;
            Raise(IncidentKind.JobRetriesExhausted, null, job.Id, errorCode);
        }

        /// <summary>A timer of a job fires: the attempt ran out of time, or the wait before the next attempt is over.</summary>
        public Result JobTimer(WorkTimer timer)
        {
            var job = _work.Jobs.FirstOrDefault(candidate => RefOf(candidate) == timer.Ref);
            if (job is null || !job.IsOpen || job.Parked is not null)
            {
                timer.Status = TimerStatus.Cancelled;
            }
            else if (timer.Kind == TimerKind.JobRetry)
            {
                if (job.Status == WorkJobStatus.Waiting)
                {
                    Offer(job);
                }
            }
            else if (job.Status is WorkJobStatus.Ready or WorkJobStatus.Leased)
            {
                Fail(job, "Timeout", "The attempt ran out of time.", retry: true);
            }

            return Result.Success();
        }

        /// <summary>The tree is suspended: the outcome waits on the job and is applied when the tree is resumed.</summary>
        public void Park(WorkJob job, string outcome, string? result, string? errorCode, string? message)
        {
            job.Parked = outcome;
            job.Result = result ?? job.Result;
            job.ErrorCode = errorCode ?? job.ErrorCode;
            job.LastError = message ?? job.LastError;
            job.Version++;
            Line(HistoryKind.JobOutcomeDeferred, line =>
            {
                line.RefId = job.Id;
                line.Details = DataValue.MapOf(("outcome", outcome)).ToJson();
            });
        }

        // ---- suspend, resume, move ------------------------------------------------------------------------------

        /// <summary>The tree this case belongs to is suspended.</summary>
        public bool Suspended => _work.Root.Case.Status == CaseStatus.Suspended;

        /// <summary>A command of a person or an operator that needs a running tree.</summary>
        public Result Working(Func<Run, Answer> command) =>
            Suspended ? Result.Failure(WorkflowErrors.Case.Suspended)
            : Case.Status == CaseStatus.Faulted
                ? Result.Failure(WorkflowErrors.Case.Faulted)
                : Guarded(command);

        public void Hold(string reason, bool fault = false)
        {
            Case.Status = fault ? CaseStatus.Faulted : CaseStatus.Suspended;
            foreach (var task in _work.Tasks.Where(task => task.Status is WorkTaskStatus.Ready or WorkTaskStatus.Reserved))
            {
                task.ResumeStatus = task.Status;
                task.Status = WorkTaskStatus.Suspended;
                task.Version++;
            }

            foreach (var timer in _work.Timers.Where(timer => timer.IsPending))
            {
                timer.Status = TimerStatus.Held;
                timer.RemainingSeconds = (long)(timer.BusinessTime ? Calendar.Between(_context.Now, timer.DueAt) : timer.DueAt - _context.Now).TotalSeconds;
                timer.LeaseOwner = null;
                timer.LeaseUntil = null;
                timer.Version++;
            }

            if (fault) return;
            Line(HistoryKind.CaseSuspended, line => line.CommentText = reason);
            Tell(FactKind.CaseSuspended, fact => fact with { Reason = reason });
        }

        public void Unhold(string? reason, bool fault = false)
        {
            Case.Status = CaseStatus.Running;
            foreach (var task in _work.Tasks.Where(task => task.Status == WorkTaskStatus.Suspended))
            {
                task.Status = task.ResumeStatus ?? WorkTaskStatus.Ready;
                task.ResumeStatus = null;
                task.Version++;
            }

            foreach (var timer in _work.Timers.Where(timer => timer.IsHeld))
            {
                timer.Status = TimerStatus.Pending;
                timer.DueAt = After(_context.Now, TimeSpan.FromSeconds(Math.Max(0, timer.RemainingSeconds ?? 0)), timer.BusinessTime);
                timer.RemainingSeconds = null;
                timer.Version++;

                // A deadline moves with the timer that marks it: the suspension costs nobody any time.
                if (timer.Kind == TimerKind.TaskDue && timer.TaskId is { } taskId && TaskOf(taskId) is { } task)
                {
                    task.DueAt = timer.DueAt;
                }
                else if (timer.Kind == TimerKind.JobTimeout && _work.Jobs.FirstOrDefault(candidate => RefOf(candidate) == timer.Ref) is { } job)
                {
                    job.DeadlineAt = timer.DueAt;
                }
            }

            if (fault) return;
            Line(HistoryKind.CaseResumed, line => line.CommentText = reason);
            Tell(FactKind.CaseResumed, fact => fact);
        }

        /// <summary>After a resume: the outcome that waited on the job, the kept messages the step waits for, then whatever is automatic.</summary>
        public void Continue()
        {
            if (_work.Jobs.FirstOrDefault(candidate => candidate.IsOpen && candidate.Parked is not null) is { } job)
            {
                if (job.Parked == WorkJob.ParkedCompleted)
                {
                    Finish(job, job.Result is { } json ? DataValue.Parse(json) : DataValue.Null);
                }
                else
                {
                    Fail(job, job.ErrorCode ?? "FAILED", job.LastError, retry: job.Parked == WorkJob.ParkedFailedRetry);
                }
            }

            if (Case.Status == CaseStatus.Running)
            {
                OfferKept();
                Advance();
            }
        }

        /// <summary>The steps of the flow this case runs: the main flow for a root or a called case, its own branch for a branch.</summary>
        public HashSet<string> Region()
        {
            var start = _definition.Start.Code;
            if (Case.BranchCode is { } branch && Case.ParentStep is { } fork)
            {
                start = _definition.FindStep(fork)?.Branches.OrEmpty().FirstOrDefault(candidate => candidate.Code == branch)?.Start ?? start;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal) { start };
            var open = new Queue<string>([start]);
            while (open.Count > 0)
            {
                foreach (var exit in _definition.ExitsOf(open.Dequeue()).Where(exit => seen.Add(exit.To)))
                {
                    open.Enqueue(exit.To);
                }
            }

            return seen;
        }

        /// <summary>Pins the case to the other version, with the codes its steps have there.</summary>
        public void Repin(VersionMove move)
        {
            var (fromVersion, fromStep) = (Case.DefinitionVersion, Case.Step);
            Case.DefinitionId = move.Target.Id;
            Case.DefinitionVersion = move.Target.Version;
            Case.Step = move.StepOf(Case.Step);
            Case.PreviousStep = Case.PreviousStep is { } previous ? move.StepOf(previous) : null;
            foreach (var task in _work.Tasks.Where(task => task.IsOpen && move.StepOf(task.Step) != task.Step))
            {
                task.Step = move.StepOf(task.Step);
                task.Version++;
            }

            foreach (var job in _work.Jobs.Where(job => job.IsOpen && move.StepOf(job.Step) != job.Step))
            {
                job.Step = move.StepOf(job.Step);
                job.Version++;
            }

            // A child names the step of this case it hangs from: a branch its fork, a called case its call step.
            foreach (var child in _work.Children.Where(child => child.Case.ParentStep is { } hung && move.StepOf(hung) != hung))
            {
                For(child);
                child.Case.ParentStep = move.StepOf(child.Case.ParentStep!);
            }

            if (DataValue.Parse(Case.StepActors).AsMap() is { Count: > 0 } ledger)
            {
                var renamed = OrderedMap<DataValue>.Empty;
                foreach (var (step, people) in ledger)
                {
                    renamed = renamed.Set(move.StepOf(step), people);
                }

                Case.StepActors = new DataMap(renamed).ToJson();
            }

            Line(HistoryKind.VersionChanged, line =>
            {
                line.FromStep = fromStep;
                line.ToStep = Case.Step;
                line.RefId = move.PlanId;
                line.CommentText = $"Version {fromVersion} to version {Case.DefinitionVersion}";
            });
            Tell(FactKind.CaseVersionChanged, fact => fact with { FromVersion = fromVersion, Subject = move.PlanId });
        }

        public void Jump(string to, string reason)
        {
            var from = Case.Step;
            var target = _definition.StepOf(to);
            CloseWork();
            Case.Participants = "{}";
            Case.PreviousStep = from;
            Case.Step = target.Code;
            Case.StepVisit++;
            Case.StepEnteredAt = _context.Now;
            Line(HistoryKind.OperatorMoved, line =>
            {
                line.FromStep = from;
                line.ToStep = target.Code;
                line.CommentText = reason;
            });
            Tell(FactKind.StepChanged, fact => fact with { FromStep = from, ToStep = target.Code, Trigger = "operator" });
            Enter(target);
            Advance();
        }

        // ---- incidents ------------------------------------------------------------------------------------------

        /// <summary>Opens an incident on the case, or counts one more occurrence of the one that is open already.</summary>
        public Incident Raise(IncidentKind kind, string? cause, Guid? refId, string? details)
        {
            var text = details is { Length: > 2000 } ? details[..2000] : details;
            var open = _work.Incidents.FirstOrDefault(known =>
                known.IsOpen && known.Kind == kind && known.Cause == cause && known.RefId == refId && known.StepVisit == Case.StepVisit);
            if (open is not null)
            {
                open.Occurrences++;
                open.LastSeenAt = _context.Now;
                open.Details = text ?? open.Details;
                open.Version++;
                return open;
            }

            var incident = new Incident
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                Kind = kind,
                Cause = cause,
                Step = Case.Step,
                StepVisit = Case.StepVisit,
                RefId = refId,
                Details = text,
                Occurrences = 1,
                FirstSeenAt = _context.Now,
                LastSeenAt = _context.Now,
                Status = IncidentStatus.Open,
            };
            _work.Add(incident);
            Line(HistoryKind.IncidentOpened, line =>
            {
                line.RefId = incident.Id;
                line.Details = DataValue.MapOf(("kind", kind.ToString()), ("cause", cause ?? string.Empty)).ToJson();
            });
            Tell(FactKind.IncidentRaised, fact => fact with { Incident = incident });
            return incident;
        }

        public void Settle(Incident incident, string resolution)
        {
            incident.ParkedFactJson = null;
            incident.Status = IncidentStatus.Resolved;
            incident.Resolution = resolution;
            incident.ResolvedAt = _context.Now;
            incident.ResolvedBy = _actor?.Id;
            incident.Version++;
            Line(HistoryKind.IncidentResolved, line =>
            {
                line.RefId = incident.Id;
                line.Details = DataValue.MapOf(("resolution", resolution)).ToJson();
            });
            Tell(FactKind.IncidentResolved, fact => fact with { Incident = incident, Resolution = resolution });
        }

        /// <summary>Tries again what the incident stopped. A cause that is still there refuses the repair.</summary>
        public Result Repair(Incident incident)
        {
            switch (incident.Kind)
            {
                case IncidentKind.NobodyResolved
                    when incident.RefId is { } taskId && TaskOf(taskId) is { IsOpen: true } task && _definition.StepOf(task.Step).Task is { } block:
                    var candidates = Candidates(block.Actors ?? _context.QueueFor(Case, block.Queue)?.Audience);
                    if (candidates.Count == 0)
                    {
                        candidates = Candidates(block.Fallback);
                    }

                    if (candidates.Count == 0)
                    {
                        return Result.Failure(WorkflowErrors.Incident.StillFailing);
                    }

                    foreach (var (kind, value) in candidates.Where(added => !task.Candidates.Any(old => old.Kind == added.Kind && old.Value == added.Value)).ToList())
                    {
                        task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value });
                    }

                    task.Version++;
                    Settle(incident, "Repaired");
                    return Result.Success();

                case IncidentKind.JobRetriesExhausted
                    when incident.RefId is { } jobId && _work.Jobs.FirstOrDefault(candidate => candidate.Id == jobId) is { Status: WorkJobStatus.Incident } job:
                    job.RetriesLeft = BlockOf(job).Retries ?? _context.JobRetries;
                    job.Attempt++;
                    Offer(job);
                    break;

                case IncidentKind.TimerFailing
                    when incident.RefId is { } timerId && _work.Timers.FirstOrDefault(candidate => candidate.Id == timerId) is { Status: TimerStatus.Failed } timer:
                    timer.Attempts = 0;
                    timer.Status = TimerStatus.Pending;
                    timer.DueAt = _context.Now;
                    timer.Version++;
                    break;

                case IncidentKind.MoveFailed when incident.TriggerKind == "Command":
                    break;
                default:
                    // Legacy MoveFailed incidents have no persisted fact to replay.
                    // A successful retry of the originating command settles them when the visit ends.
                    return Result.Failure(WorkflowErrors.Incident.StillFailing);
            }

            Settle(incident, "Resolved");
            return Result.Success();
        }

        public static bool IsCandidate(WorkTask task, Actor actor)
        {
            var id = actor.Id.ToString("D");
            return task.Candidates.Any(candidate => candidate.Kind switch
            {
                CandidateKind.User => candidate.Value == id,
                CandidateKind.Group => candidate.GroupKeys().Any(actor.Groups.Contains),
                CandidateKind.Permission => actor.Permissions.Contains(candidate.Value),
                _ => false,
            });
        }

        public bool Matches(ActorRule rule, Actor actor) =>
            People(rule).Contains(actor.Id)
            || rule.GroupKeys(_definition.Owner, Case.Scope).Any(actor.Groups.Contains)
            || (rule.Permission is { } permission && actor.Permissions.Contains(permission));

        private bool ActedOn(string step, DataValue subject) =>
            _work.Root.Tree().Any(member => DataValue.Parse(member.Case.StepActors).Find(step)?.AsList()?.Contains(subject) == true)
            || _work.Root.ArchivedActorLedgers.Any(ledger => ledger.Find(step)?.AsList()?.Contains(subject) == true);

        public bool Permitted(Transition transition, Actor actor)
        {
            if (transition.Rights is not { } rights)
            {
                return true;
            }

            if (rights.Allow is { } allow && !Matches(allow, actor))
            {
                return false;
            }

            if (rights.EffectiveNotStarter && Case.StartedBy == actor.Id)
            {
                return false;
            }

            var id = DataValue.Of(actor.Id.ToString("D"));
            return !rights.NotActorOf.OrEmpty().Any(step => ActedOn(step, id));
        }

        /// <summary>Why the action is refused, or null when it may be taken.</summary>
        public Result? Refusal(Transition transition, Actor actor, ManualAction action)
        {
            if (!Permitted(transition, actor))
            {
                return Result.Failure(WorkflowErrors.Action.NotPermitted);
            }

            if (!RuleEvaluator.Holds(transition.Condition, Scope()))
            {
                return Result.Failure(WorkflowErrors.Action.ConditionFalse);
            }

            var invalid = new List<string>();
            if (action.Comment?.Length > 2000)
            {
                invalid.Add("comment");
            }

            if (action.Reason?.Length > 100)
            {
                invalid.Add("reason");
            }

            if (transition.EffectiveRequiresComment && string.IsNullOrWhiteSpace(action.Comment))
            {
                invalid.Add("comment");
            }

            var reasons = transition.ReasonList is { } list ? _definition.Document.ReasonLists?.Find(list) : null;
            if (action.Reason is null ? transition.EffectiveRequiresReason : reasons?.Any(reason => reason.Code == action.Reason) != true)
            {
                invalid.Add("reason");
            }

            var form = transition.Form.OrEmpty();
            invalid.AddRange(action.Inputs.Keys.Where(key => form.All(field => field.Key != key)));
            foreach (var field in form)
            {
                var value = action.Inputs.Find(field.Key);
                if (value is null or DataNull)
                {
                    if (field.EffectiveRequired)
                    {
                        invalid.Add(field.Key);
                    }
                }
                else if (_definition.FindVariable(field.Key) is not { } declaration || !VariableRules.Fits(declaration, value) || !Fits(field, value))
                {
                    invalid.Add(field.Key);
                }
            }

            return invalid.Count == 0 ? null : Result.Failure([.. invalid.Select(key => WorkflowErrors.Action.InputsInvalid with { Field = key })]);
        }

        /// <summary>Writes the person into the ledger of the current step, which `notActorOf` reads.</summary>
        public void Remember(Actor actor)
        {
            var root = _work.Root.Case;
            var ledger = DataValue.Parse(root.StepActors).AsMap() ?? OrderedMap<DataValue>.Empty;
            var id = DataValue.Of(actor.Id.ToString("D"));
            var people = (ledger.Find(Case.Step)?.AsList()).OrEmpty().Where(known => known != id).Append(id);
            root.StepActors = new DataMap(ledger.Set(Case.Step, DataValue.ListOf(people)).Set(LastActor, DataValue.ListOf([id]))).ToJson();
        }

        private static bool Fits(FormField field, DataValue value) => value switch
        {
            DataNumber number => (field.Min is not { } min || number.Value >= min) && (field.Max is not { } max || number.Value <= max),
            DataText text => (field.MaxLength is not { } length || text.Value.Length <= length)
                && (field.Type != FormFieldType.Select || field.Options is null || field.Options.Any(option => option.Value == value)),
            DataList list => field.Type != FormFieldType.Multiselect || field.Options is null
                || list.Items.All(item => field.Options.Any(option => option.Value == item)),
            _ => true,
        };

        private List<(CandidateKind Kind, string Value)> Candidates(ActorRule? rule, WorkTask? task = null)
        {
            var candidates = new List<(CandidateKind, string)>();
            if (rule is null)
            {
                return candidates;
            }

            candidates.AddRange(People(rule, task).Select(person => (CandidateKind.User, person.ToString("D"))));
            candidates.AddRange(rule.GroupKeys(_definition.Owner, Case.Scope).Select(group => (CandidateKind.Group, group)));
            if (rule.Permission is { } permission)
            {
                candidates.Add((CandidateKind.Permission, permission));
            }

            return candidates;
        }

        /// <summary>
        /// The people a rule names one by one, in order: its users as written, the manager it asks for, the starter.
        /// With a task, `holder` means the person who holds it, or its named candidates while nobody does.
        /// </summary>
        private List<Guid> People(ActorRule rule, WorkTask? task = null, bool members = false)
        {
            var people = new List<Guid>();
            var scope = Scope();

            static void Add(List<Guid> into, DataValue? value)
            {
                foreach (var item in value is DataList list ? list.Items : [value ?? DataValue.Null])
                {
                    if (item is DataText text && Guid.TryParse(text.Value, out var id) && !into.Contains(id))
                    {
                        into.Add(id);
                    }
                }
            }

            foreach (var user in rule.Users.OrEmpty())
            {
                Add(people, user switch
                {
                    LiteralUser literal => DataValue.Of(literal.Subject),
                    ReferenceUser reference => RuleEvaluator.Read(reference.Path, scope),
                    _ => null,
                });
            }

            if (rule.ManagerOf is { } managerOf)
            {
                var subjects = new List<Guid>();
                Add(subjects, managerOf.Of switch
                {
                    StarterSubject when Case.StartedBy is { } starter => DataValue.Of(starter.ToString("D")),
                    HolderSubject when task?.Assignee is { } held => DataValue.Of(held.ToString("D")),
                    ReferenceSubject reference => RuleEvaluator.Read(reference.Path, scope),
                    _ => null,
                });
                var source = managerOf.EffectiveSource(_definition.Owner);
                var managers = _context.Managers
                    .Where(link => subjects.Contains(link.Subject) && link.Source == source && link.Relation == managerOf.EffectiveRelation)
                    .Select(link => link.Manager);
                foreach (var manager in managers.Where(manager => !people.Contains(manager)).ToList())
                {
                    people.Add(manager);
                }
            }

            if (rule.HasStarter && Case.StartedBy is { } person && !people.Contains(person))
            {
                people.Add(person);
            }

            // A list of candidates keeps a group as a group; a list of recipients names its people.
            if (members)
            {
                foreach (var member in rule.GroupKeys(_definition.Owner, Case.Scope)
                    .SelectMany(group => _context.Members.GetValueOrDefault(group) ?? [])
                    .Distinct()
                    .Where(member => !people.Contains(member))
                    .ToList())
                {
                    people.Add(member);
                }
            }

            if (rule.HasHolder && task is not null)
            {
                IEnumerable<Guid> holders = task.Assignee is { } holder
                    ? [holder]
                    : task.Candidates.Where(candidate => candidate.Kind == CandidateKind.User).Select(candidate => Guid.Parse(candidate.Value));
                foreach (var one in holders.Where(one => !people.Contains(one)).ToList())
                {
                    people.Add(one);
                }
            }

            return people;
        }

        // ---- record ---------------------------------------------------------------------------------------------

        public void Line(HistoryKind kind, Action<HistoryEntry> fill)
        {
            var line = new HistoryEntry
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                Seq = ++Case.LastSeq,
                Kind = kind,
                ActorId = _actor?.Id,
                Client = _context.Client,
                At = _context.Now,
            };
            fill(line);
            _work.Add(line);
        }

        public void Tell(FactKind kind, Func<EngineFact, EngineFact> fill)
        {
            // Older pods increment EventSeq for every topic. After such a write, every
            // stream starts above the highest sequence a consumer could already have seen.
            if (Case.StreamCheckpoint != Case.EventSeq)
            {
                Case.CaseEventSeq = Case.EventSeq;
                Case.TaskEventSeq = Case.EventSeq;
                Case.JobEventSeq = Case.EventSeq;
            }

            Case.StreamCheckpoint = ++Case.EventSeq;
            var sequence = kind switch
            {
                FactKind.TaskCreated or FactKind.TaskAssigned or FactKind.TaskReleased or FactKind.TaskCompleted
                    or FactKind.TaskCancelled or FactKind.TaskOverdue or FactKind.TaskEscalated or FactKind.NotificationRequested => ++Case.TaskEventSeq,
                FactKind.JobCreated or FactKind.JobCancelled => ++Case.JobEventSeq,
                _ => ++Case.CaseEventSeq,
            };
            _work.Add(fill(new EngineFact(kind, sequence, _context.Now)));
        }
    }
}
