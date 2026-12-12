using System.Globalization;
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
        var opened = Open(context, request);
        if (opened.IsFailure)
        {
            return Result.Failure<CaseWork>([.. opened.Errors]);
        }

        var (work, run) = opened.Value;
        var result = run.Guarded(() =>
        {
            run.Line(HistoryKind.CaseOpened, line => line.ToStep = work.Case.Step);
            run.Tell(FactKind.CaseStarted, fact => fact with { ToStep = work.Case.Step });
            run.Enter(context.Definition.Start);
            run.Advance();
            return Result.Success();
        });
        return result.IsSuccess ? work : Result.Failure<CaseWork>([.. result.Errors]);
    }

    /// <summary>
    /// Whether this start would be let in: the rights and the checks of <see cref="Start"/>, and nothing is opened.
    /// A start that finds a case already open for its business key is judged by this first, so that a repeat is
    /// never a way around the rule of who may start.
    /// </summary>
    public static Result MayStart(EngineContext context, StartRequest request)
    {
        var opened = Open(context, request);
        return opened.IsSuccess ? Result.Success() : Result.Failure([.. opened.Errors]);
    }

    /// <summary>The checks of a start, and the case it would open: not entered yet, and stored by nobody.</summary>
    private static Result<(CaseWork Work, Run Run)> Open(EngineContext context, StartRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var definition = context.Definition;
        var access = definition.Document.Access;
        if (request.Starter is null && definition.UsesStarter)
        {
            return WorkflowErrors.Case.StarterRequired;
        }

        if (context.Client is { } client && !definition.OwnedBy(client))
        {
            return WorkflowErrors.Client.NotOwner;
        }

        var problems = VariableRules.Check(definition.Document.Variables, request.Variables, whole: true);
        if (problems.Count > 0)
        {
            return Result.Failure<(CaseWork, Run)>([.. problems.Select(key => WorkflowErrors.Case.VariablesInvalid with { Field = key })]);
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
        foreach (var kept in request.Kept)
        {
            work.Adopt(kept);
        }

        var run = new Run(context, work, request.Starter);
        if (access?.Start is { } rule && request.Starter is { } starter && !run.Matches(rule, starter))
        {
            return WorkflowErrors.Case.StartNotPermitted;
        }

        return (work, run);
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

            if (!Run.IsCandidate(task, actor))
            {
                return WorkflowErrors.Task.NotCandidate;
            }

            if (run.Voting() is not null && run.HasOtherBallot(actor.Id, task))
            {
                return WorkflowErrors.Task.OneVoteEach;
            }

            // An excluded owner: separation of duties refuses this person every action of the task, so they do not take it.
            if (run.Barred(actor.Id))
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

            run.Free(task);
            run.Line(HistoryKind.TaskReleased, line =>
            {
                line.TaskId = task.Id;
                line.Subject = actor.Id;
            });
            run.Tell(FactKind.TaskReleased, fact => fact with { Task = task, Subject = actor.Id, Cause = "Released" });

            // A task of a push queue goes to a colleague who is free now, not back to who gave it up. With nobody
            // free it waits for the distribution round like a new task.
            if (task.AwaitsAllocation)
            {
                run.Distribute(task, except: actor.Id);
            }

            return Result.Success();
        });

    /// <summary>
    /// The holder hands a task to another person, who holds it from then on. <paramref name="to"/> comes with the
    /// groups the directory holds for them: a person the step has no task action for is refused, and the holder
    /// keeps the task.
    /// </summary>
    public static Result Delegate(EngineContext context, CaseWork work, Guid taskId, Actor actor, Actor to, string? comment) =>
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

            if (to.Id == actor.Id || run.Barred(to.Id) || run.HasNoAction(to))
            {
                return WorkflowErrors.Task.NotCandidate;
            }

            task.DelegatedBy = actor.Id;
            run.Hand(task, to.Id, HistoryKind.TaskDelegated, "Delegated", comment);
            return Result.Success();
        });

    /// <summary>
    /// An administrator gives a task to a person, or back to its candidates when no person is named. A reason is
    /// required; whether the caller is an administrator is decided before the engine is called. A person the step
    /// has no task action for is refused, as in <see cref="Delegate"/>.
    /// </summary>
    public static Result Reassign(EngineContext context, CaseWork work, Guid taskId, Actor administrator, Actor? to, string? reason) =>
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

            if (string.IsNullOrWhiteSpace(reason))
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

            if (to is { } person)
            {
                if (run.Barred(person.Id) || run.HasNoAction(person))
                {
                    return WorkflowErrors.Task.NotCandidate;
                }

                if (task.Assignee != person.Id)
                {
                    task.DelegatedBy = null;
                    run.Hand(task, person.Id, HistoryKind.TaskReassigned, "Reassigned", reason);
                }

                return Result.Success();
            }

            if (task.Assignee is { } previous)
            {
                run.Free(task);
                task.DelegatedBy = null;
                run.Line(HistoryKind.TaskReassigned, line =>
                {
                    line.TaskId = task.Id;
                    line.CommentText = reason;
                });
                run.Tell(FactKind.TaskReleased, fact => fact with { Task = task, Subject = previous, Cause = "Reassigned" });
                if (task.AwaitsAllocation)
                {
                    run.Distribute(task, except: previous);
                }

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
                // One vote each: a person who took the ballot of another has no second vote.
                if (run.HasOtherBallot(actor.Id, task))
                {
                    return WorkflowErrors.Task.OneVoteEach;
                }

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
            run.Remember(actor, task.DelegatedBy);
            run.Move(transition, task.Id, action);
            run.Advance();
            return Result.Success();
        });

    /// <summary>
    /// A person takes an action the current step offers on the case itself. <paramref name="stepVisit"/> is the visit
    /// the action was offered at, as the case was read: once the case has left it, the action is refused, also when
    /// the step it stands at now offers an action of the same code.
    /// </summary>
    public static Result Act(EngineContext context, CaseWork work, Actor actor, ManualAction action, int stepVisit) =>
        new Run(context, work, actor).Working(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (stepVisit != work.Case.StepVisit)
            {
                return WorkflowErrors.Action.StepMoved;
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

    /// <summary>
    /// Asks, on the data as it stands, for every manager a rule of the tree names through that data
    /// (`managerOf: { of: { $: … } }`). It changes nothing: the people whose links the context lacks are then in
    /// <see cref="EngineContext.ManagersMissing"/>.
    /// </summary>
    public static void AskManagers(EngineContext context, CaseWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        foreach (var member in work.Root.Tree())
        {
            var rules = context.Of(member.Case).Compiled.ManagerRules;
            if (rules.Count == 0)
            {
                continue;
            }

            var run = new Run(context, member, null);
            foreach (var rule in rules)
            {
                run.Subjects(rule.ManagerOf!);
            }
        }
    }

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

            // The addressed case and, for the same keys, its open branches and theirs: a branch reads the copy the
            // fork gave it, and would wait on the old value for ever. A called case has variables of its own.
            var reached = WithBranches(work).Select(run.For).ToList();
            foreach (var target in reached)
            {
                target.Take(values);
                target.Retitle();
                target.Line(HistoryKind.VariablesChanged, line => line.Inputs = target.Masked(values));
            }

            foreach (var target in reached)
            {
                target.Advance();
            }

            // A kept message whose condition reads the variables may be taken now: no step is entered, so it is offered here.
            run.OfferTree();
            return Result.Success();
        });

    /// <summary>The case and the open branches under it, at any depth; the cases it called are left out.</summary>
    private static IEnumerable<CaseWork> WithBranches(CaseWork work)
    {
        yield return work;
        foreach (var branch in work.Children.Where(child => child.Case.IsOpen && child.Case.BranchCode is not null).ToList())
        {
            foreach (var member in WithBranches(branch))
            {
                yield return member;
            }
        }
    }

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

            if (string.IsNullOrWhiteSpace(reason))
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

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

            var members = work.Tree().Where(member => member.Case.Status == CaseStatus.Suspended).ToList();
            foreach (var member in members)
            {
                run.For(member).Unhold(reason);
            }

            // Each case goes on in a command of its own (its Continue timer), the root first, then its children in
            // the order they were opened: what waited for one case cannot undo the resume of the others.
            foreach (var member in members.Where(member => member.Case.Status == CaseStatus.Running))
            {
                run.For(member).ArmContinue();
            }

            return Result.Success();
        });

    /// <summary>
    /// An operator's repair: the case is put at another step of its own flow. The leftovers of the visit are closed,
    /// no exit or transition effect runs, and the step is entered as usual.
    /// </summary>
    public static Result MoveTo(EngineContext context, CaseWork work, string to, string? reason, Actor? actor) =>
        new Run(context, work, actor).Working(run =>
        {
            if (!work.Case.IsOpen)
            {
                return WorkflowErrors.Case.Closed;
            }

            if (string.IsNullOrWhiteSpace(reason))
            {
                return WorkflowErrors.Action.InputsInvalid with { Field = "reason" };
            }

            if (!run.Region().Contains(to))
            {
                return WorkflowErrors.Action.NotOffered with { Message = $"Step '{to}' is not in the flow of this case." };
            }

            run.Jump(to, reason);
            return Result.Success();
        });

    /// <summary>The open cases of a tree that a version move takes along: the ones on the version it moves from.</summary>
    private static List<CaseWork> Moving(CaseWork work, VersionMove move) =>
        [.. work.Root.Tree().Where(member => member.Case.IsOpen && member.Case.DefinitionId == move.FromDefinitionId)];

    /// <summary>
    /// Why the tree of a case cannot follow a version move as it stands; empty when it can. A case moves when its
    /// step, the steps of its open tasks and jobs, its queues and the transitions its timers wait for all exist in
    /// the other version, each of the same kind, and when what it holds and waits for means the same there: its
    /// variables fit the declarations of the other version, the fork it waits in joins the same branches the same
    /// way, the call it waits in calls the same definition, its open ballots are counted the same way, and the
    /// messages that wait for it are still declared. Nothing is converted on the way: a case that differs stays.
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

            if (source.FindStep(member.Case.Step) is { } from && from.Kind != to.Kind)
            {
                problems.Add($"Step '{member.Case.Step}' is a {from.Kind} and step '{step}' of version {move.Target.Version} is a {to.Kind}.");
            }
            else if (source.FindStep(member.Case.Step) is { Kind: StepKind.Fork } fork && !SameJoin(fork, to))
            {
                // The case counts the arrivals of the branches it opened: another join or other branches would be counted wrong.
                problems.Add($"Step '{step}' joins its branches in another way in version {move.Target.Version}: a case that waits for its branches cannot follow.");
            }
            else if (source.FindStep(member.Case.Step) is { Kind: StepKind.Call } call && call.Call?.Definition != to.Call?.Definition)
            {
                problems.Add($"Step '{step}' calls another definition in version {move.Target.Version}: a case that waits for its call cannot follow.");
            }

            var data = DataValue.Parse(member.Case.Data).AsMap() ?? OrderedMap<DataValue>.Empty;
            foreach (var key in VariableRules.Check(target.Document.Variables, data, whole: true).Distinct(StringComparer.Ordinal))
            {
                problems.Add(data.Find(key) is null or DataNull
                    ? $"Variable '{key}' is required in version {move.Target.Version} and the case has no value for it."
                    : $"The value the case holds for variable '{key}' does not fit version {move.Target.Version}.");
            }

            foreach (var name in member.Messages.Select(row => row.Name).Distinct(StringComparer.Ordinal).Where(name => target.FindMessage(name) is null))
            {
                problems.Add($"Message '{name}' waits for the case and is not declared in version {move.Target.Version}.");
            }

            if (member.Case is { BranchCode: { } branch, ParentStep: { } forked }
                && member.Parent is { } parent
                && parent.Case.DefinitionId == member.Case.DefinitionId
                && !(target.FindStep(move.StepOf(forked))?.Branches.OrEmpty().Any(known => known.Code == branch) ?? false))
            {
                problems.Add($"Branch '{branch}' of step '{move.StepOf(forked)}' is not in version {move.Target.Version}.");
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

                if (target.FindStep(move.StepOf(task.Step))?.Task is { } block && !Equals(source.FindStep(task.Step)?.Task?.Multi, block.Multi))
                {
                    problems.Add($"Step '{task.Step}' counts its votes in another way in version {move.Target.Version}: its open ballots cannot follow.");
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

        return [.. problems.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>True when two versions of a fork open the same branches and wait for them the same way.</summary>
    private static bool SameJoin(Step from, Step to) =>
        Equals(from.Join ?? Join.All, to.Join ?? Join.All)
        && from.Branches.OrEmpty().Select(branch => branch.Code).ToHashSet(StringComparer.Ordinal).SetEquals(to.Branches.OrEmpty().Select(branch => branch.Code))
        && from.EndEarlyOn.OrEmpty().ToHashSet(StringComparer.Ordinal).SetEquals(to.EndEarlyOn.OrEmpty());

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
    public static Result RecordFault(EngineContext context, CaseWork work, string cause, string details) =>
        new Run(context, work, null).Guarded(run =>
        {
            if (work.Case.IsOpen)
            {
                run.Raise(IncidentKind.MoveFailed, cause, null, details);
            }

            return Result.Success();
        });

    /// <summary>
    /// The outcome of a job met a data error while it was applied. It is accepted all the same: it waits on the job,
    /// beside the incident, and is applied when the incident is resolved (§5.2b). A later answer of the worker
    /// replaces it.
    /// </summary>
    public static Result ParkOutcome(EngineContext context, CaseWork work, Guid jobId, string outcome, string? result, string? errorCode, string? message) =>
        new Run(context, work, null).Guarded(run =>
        {
            if (work.Jobs.FirstOrDefault(candidate => candidate.Id == jobId) is not { IsOpen: true } job)
            {
                return WorkflowErrors.Job.StaleAttempt;
            }

            run.Park(job, outcome, result, errorCode, message);
            return Result.Success();
        });

    /// <summary>
    /// A message met a data error while a case took it. It is accepted all the same: every case that waits for it
    /// gets its own parked row and its Continue timer, so each takes it in a command of its own. The one that still
    /// cannot keeps its row; resolving its incident tries again (§5.2b).
    /// </summary>
    public static Result ParkDelivery(EngineContext context, CaseWork work, IncomingMessage message)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(message);
        var root = work.Root;
        return new Run(context, root, null).Guarded(run =>
        {
            var parked = false;
            foreach (var member in root.Tree().Where(member => member.Case.IsOpen))
            {
                var receiver = run.For(member);
                if (Problems(context.Of(member.Case).Compiled, message, out var declared).Length > 0 || declared is null || !receiver.Awaits(message.Name))
                {
                    continue;
                }

                receiver.Park(message);
                parked = true;
                if (member.Case.Status == CaseStatus.Running)
                {
                    receiver.ArmContinue();
                }
            }

            return parked ? Result.Success() : WorkflowErrors.Message.NotAwaited;
        });
    }

    /// <summary>
    /// The last allowed attempt of a timer failed: the timer is tried no more and an incident says so, both in this
    /// one command, and the case goes on. With a <paramref name="claim"/>, only the worker round that holds the timer
    /// gives it up; a round that lost its claim changes nothing.
    /// </summary>
    public static Result GiveUpTimer(EngineContext context, CaseWork work, Guid timerId, string? error, string? claim = null) =>
        new Run(context, work, null).Guarded(run =>
        {
            var timer = work.Timers.FirstOrDefault(candidate => candidate.Id == timerId);
            if (timer is null || !timer.IsPending || (claim is not null && !timer.IsHeldBy(claim, context.Now)))
            {
                return Result.Success();
            }

            timer.GiveUp(error);
            if (work.Case.IsOpen)
            {
                run.Raise(IncidentKind.TimerFailing, null, timerId, error);
            }

            return Result.Success();
        });

    /// <summary>An operator says the cause of an incident is gone: the engine tries again what the incident stopped.</summary>
    public static Result ResolveIncident(EngineContext context, CaseWork work, Guid incidentId, Actor? actor) =>
        new Run(context, work, actor).Working(run =>
        {
            var incident = work.Incidents.FirstOrDefault(candidate => candidate.Id == incidentId && candidate.IsOpen);
            return incident is null ? Result.Failure(WorkflowErrors.Incident.NotFound) : run.Repair(incident);
        });

    /// <summary>
    /// A client system reports the result of a job, from whichever attempt: work done is work done. The case leaves
    /// the job step. On a suspended tree the result waits on the job until the tree is resumed.
    /// </summary>
    public static Result CompleteJob(EngineContext context, CaseWork work, Guid jobId, DataValue result, Guid? leaseToken = null, bool pull = false) =>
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

            // A token must be the one of the lease as it stands. Over the pull API a leased job is reported with its
            // token and by nobody else. A lease that ran out and that no other worker took still reports its result:
            // work done is work done.
            if (leaseToken is { } token ? token != job.LeaseToken : pull && job.Status == WorkJobStatus.Leased)
            {
                return WorkflowErrors.Job.LeaseLost;
            }

            if (run.Suspended)
            {
                // One outcome waits for the resume; a repeat of it changes nothing.
                if (job.Parked != WorkJob.ParkedCompleted)
                {
                    run.Park(job, WorkJob.ParkedCompleted, result.ToJson(), null, null);
                }

                return Result.Success();
            }

            // An outcome that waits on a running case met a data error before: this answer replaces it and is applied now.
            run.Finish(job, result);
            return Result.Success();
        });

    /// <summary>
    /// A client system reports that an attempt of a job failed. In order: the 'jobFailed' transition of this error
    /// code; another attempt after a growing wait, when one is asked for and retries are left; the 'jobFailed'
    /// transition of any error; else the job stops as an incident and the case waits for a person.
    /// </summary>
    public static Result FailJob(
        EngineContext context, CaseWork work, Guid jobId, string errorCode, string? message, bool retry = false, int? attempt = null, Guid? leaseToken = null,
        bool pull = false) =>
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

            // Over the pull API a failure is the word of the worker that holds the lease now: a worker whose lease
            // ran out is not heard, since the same attempt is free for another worker.
            if (leaseToken is { } token
                ? token != job.LeaseToken || (pull && job.LeaseUntil < context.Now)
                : pull && job.Status == WorkJobStatus.Leased)
            {
                return WorkflowErrors.Job.LeaseLost;
            }

            // Nothing is being attempted: one more failure changes nothing.
            if (job.Status is WorkJobStatus.Incident or WorkJobStatus.Waiting)
            {
                return Result.Success();
            }

            if (run.Suspended)
            {
                // One outcome waits for the resume; another changes nothing.
                if (job.Parked is null)
                {
                    run.Park(job, retry ? WorkJob.ParkedFailedRetry : WorkJob.ParkedFailedFinal, null, errorCode, message);
                }

                return Result.Success();
            }

            // An outcome that waits on a running case met a data error before: this answer replaces it and is applied now.

            run.Fail(job, errorCode, message, retry);
            return Result.Success();
        });

    /// <summary>
    /// A due timer fires: its transition is taken, or its task is marked overdue. A timer of a step visit the case has
    /// left is cancelled instead; one that is not pending or not due yet is left alone. With a
    /// <paramref name="claim"/>, the timer fires only for the worker round that holds it: a round whose claim ran
    /// out, or was taken by another round, fires nothing.
    /// </summary>
    public static Result FireTimer(EngineContext context, CaseWork work, Guid timerId, string? claim = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var timer = work.Timers.FirstOrDefault(candidate => candidate.Id == timerId);
        if (timer is null || !timer.IsPending || timer.DueAt > context.Now || (claim is not null && !timer.IsHeldBy(claim, context.Now)))
        {
            return Result.Success();
        }

        return new Run(context, work, null).Guarded(run =>
        {
            timer.Version++;
            if (timer.Kind == TimerKind.Continue)
            {
                // It belongs to the case, whatever step the case stands at now.
                timer.Status = work.Case.IsOpen ? TimerStatus.Fired : TimerStatus.Cancelled;
                if (work.Case.IsOpen)
                {
                    run.Continue();
                }

                return Result.Success();
            }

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
    public static Result<DeliveryOutcome> Deliver(EngineContext context, CaseWork work, IncomingMessage message)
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
        foreach (var member in root.Tree().Where(member => member.Case.IsOpen))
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
            var parked = false;
            foreach (var (member, _) in receivers)
            {
                var receiver = run.For(member);
                if (!member.Case.IsOpen)
                {
                    continue;
                }

                if (member.Case.Status == CaseStatus.Suspended)
                {
                    // A suspended case that waits for the message gets its own row, which never expires: every
                    // receiver takes the message when it goes on, however long the tree stays suspended.
                    if (receiver.Awaits(message.Name))
                    {
                        receiver.Park(message);
                        parked = true;
                    }
                }
                else if (receiver.Receive(message.Name, message.MessageId, message.Payload, null))
                {
                    receiver.Advance();
                    taken = true;
                }
            }

            if (taken || parked)
            {
                outcome = taken ? DeliveryOutcome.Applied : DeliveryOutcome.Kept;
                return Result.Success();
            }

            if (declaration.EffectiveWhenNotAwaited == WhenNotAwaited.Refuse)
            {
                return WorkflowErrors.Message.NotAwaited;
            }

            run.Keep(message.MessageId, message.Name, message.Payload.ToJson(), declaration);
            outcome = DeliveryOutcome.Kept;
            return Result.Success();
        });
        return result.IsSuccess ? outcome : Result.Failure<DeliveryOutcome>([.. result.Errors]);
    }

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

            run.OfferTree();
            run.Advance();
            return Result.Success();
        });

    /// <summary>
    /// The kept messages of the tree are offered again to every case of it that stands at a step waiting for one. A
    /// condition can come to hold without a move — time passes, a setting changes — and then no step entry offers the
    /// message: the pending pass does, here. Nobody took one: Message.NotAwaited, and nothing is written.
    /// </summary>
    public static Result OfferKept(EngineContext context, CaseWork work)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        var root = work.Root;
        if (!root.Case.IsOpen)
        {
            return Result.Failure(WorkflowErrors.Case.Closed);
        }

        return new Run(context, root, null).Guarded(run =>
        {
            return run.OfferTree() ? Result.Success() : Result.Failure(WorkflowErrors.Message.NotAwaited);
        });
    }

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

    /// <summary>The manual transitions of the current step this person may take now.</summary>
    public static IReadOnlyList<Transition> Offered(EngineContext context, CaseWork work, Actor actor, bool onTask)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        if (!work.Case.IsOpen || work.Root.Case.Status == CaseStatus.Suspended)
        {
            return [];
        }

        var run = new Run(context, work, actor);
        return [.. context.Definition.ExitsOf(work.Case.Step)
            .Where(exit => (onTask ? exit.IsTaskAction : exit.IsCaseAction) && run.Permitted(exit, actor) && RuleEvaluator.Holds(exit.Condition, run.Scope()))];
    }

    /// <summary>
    /// Whether a person may read a case (plan 6.1). The grants are one set, the same for a case, its history, its tasks
    /// and the case list, which applies them in its query: who started a case of the tree; who holds an open task of
    /// the tree or is a candidate of one; who completed a task of the tree; whom `access.read` or `access.administer`
    /// of the definition names. A candidate of a task that is closed has no grant: it is no longer theirs to take.
    /// <paramref name="completed"/>: the person completed a task of the tree. A loaded case holds its open tasks only,
    /// so the caller asks the store.
    /// </summary>
    public static bool MayRead(EngineContext context, CaseWork work, Actor actor, bool completed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(actor);
        if (completed)
        {
            return true;
        }

        foreach (var member in work.Root.Tree())
        {
            if (member.Case.StartedBy == actor.Id
                || member.Tasks.Any(task => task.IsOpen && (task.Assignee == actor.Id || Run.IsCandidate(task, actor))))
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
        private readonly CaseWork _work;
        private readonly Actor? _actor;
        private OrderedMap<DataValue> _vars;
        private OrderedMap<DataValue> _arrivals;
        private DataValue? _message;

        // What the trigger of the transition being taken brings: the answer of a job, the votes of a step. Set while
        // the transition is chosen and its effects run, and at no other time.
        private DataValue? _job;
        private DataValue? _votes;

        /// <summary>The entry of the actor ledger that names the last person who acted in the case, whatever the step.</summary>
        private const string LastActor = "~last";

        /// <summary>The task whose action moves the case right now: `holder` in a notify effect means its holder.</summary>
        private WorkTask? _acted;
        private bool _entering;

        public Run(EngineContext context, CaseWork work, Actor? actor)
            : this(context, work, actor, [])
        {
        }

        /// <summary>One run per case the command touches; they share the command, and are saved or dropped together.</summary>
        private Run(EngineContext context, CaseWork work, Actor? actor, Dictionary<CaseWork, Run> runs)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(work);
            _context = context;
            _work = work;
            _actor = actor;
            _definition = context.Of(work.Case).Compiled;
            _vars = DataValue.Parse(work.Case.Data).AsMap() ?? OrderedMap<DataValue>.Empty;
            _arrivals = DataValue.Parse(work.Case.Arrivals).AsMap() ?? OrderedMap<DataValue>.Empty;
            _runs = runs;
            _runs[work] = this;
        }

        /// <summary>The run of another case of the tree within the same command.</summary>
        public Run For(CaseWork work) => _runs.TryGetValue(work, out var run) ? run : new Run(_context, work, _actor, _runs);

        private WorkflowCase Case => _work.Case;

        public Result Guarded(Func<Run, Answer> command) => Guarded(() => command(this));

        public Result Guarded(Func<Answer> command)
        {
            try
            {
                var result = command().Result;
                if (result.IsSuccess)
                {
                    // The data of every case is measured before any of it is written: a command that leaves a case
                    // larger than the limit is a data error, and nothing of it is kept.
                    var written = _runs.Values
                        .Select(run => (Run: run, Data: new DataMap(run._vars).ToJson(), Arrivals: new DataMap(run._arrivals).ToJson()))
                        .ToList();
                    foreach (var (run, data, arrivals) in written)
                    {
                        var bytes = System.Text.Encoding.UTF8.GetByteCount(data) + System.Text.Encoding.UTF8.GetByteCount(arrivals);
                        if (bytes > _context.MaxDataBytes)
                        {
                            throw new EngineDataException(
                                $"The data of case {run.Case.Id:D} would take {bytes} bytes; a case holds at most {_context.MaxDataBytes}.", "DataTooLarge");
                        }
                    }

                    // Every case the command touched moves its row version: two commands that touch one case never both win.
                    foreach (var (run, data, arrivals) in written)
                    {
                        run.Case.Data = data;
                        run.Case.Arrivals = arrivals;
                        run.Case.Version++;
                    }
                }

                return result;
            }
            catch (EngineDataException exception)
            {
                return Result.Failure(WorkflowErrors.Action.DataError with { Message = exception.Cause + ": " + exception.Message });
            }
        }

        public RuleScope Scope() => new()
        {
            Vars = _vars,
            Now = _context.Now,
            Job = _job,
            Step = _votes is null
                ? DataValue.MapOf(("enteredAt", RuleEvaluator.Stamp(Case.StepEnteredAt)))
                : DataValue.MapOf(("enteredAt", RuleEvaluator.Stamp(Case.StepEnteredAt)), ("votes", _votes)),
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
                    ("groups", DataValue.ListOf(_actor.Groups.Order(StringComparer.Ordinal).Select(DataValue.Of)))),
        };

        public WorkTask? TaskOf(Guid id) => _work.Tasks.FirstOrDefault(task => task.Id == id);

        // ---- moving ---------------------------------------------------------------------------------------------

        /// <summary>Takes automatic transitions until none holds or the case closes.</summary>
        public void Advance()
        {
            while (Case.Status == CaseStatus.Running)
            {
                var scope = Scope();
                var next = _definition.ExitsOf(Case.Step)
                    .FirstOrDefault(exit => exit.Trigger == TransitionTrigger.Automatic && RuleEvaluator.Holds(exit.Condition, scope));
                if (next is null)
                {
                    return;
                }

                Move(next, null, null);
            }
        }

        /// <summary>The sensitive variable a reference reads: a variable of the case, or the output of one of its branches.</summary>
        private string? Secret(FieldPath field) => field switch
        {
            { Root: FieldRoot.Vars, First: { } key } when _definition.FindVariable(key) is { EffectiveSensitive: true } => key,
            { Root: FieldRoot.Branches, Segments: { Count: >= 2 } segments } when _definition.FindVariable(segments[1]) is { EffectiveSensitive: true } => segments[1],
            _ => null,
        };

        /// <summary>
        /// A value on its way out of the service, in the input of a job or the payload of a signal. The validator
        /// refuses a sensitive variable there (WF013); for a version published before that rule this is the last door.
        /// </summary>
        private DataValue Leaving(Value value, RuleScope scope) =>
            value is ReferenceValue reference && Secret(reference.Path) is { } key
                ? throw new EngineDataException($"The sensitive variable '{key}' never leaves the service.")
                : RuleEvaluator.Resolve(value, scope);

        /// <summary>
        /// Data that leaves in an event is measured as the event will carry it: an event larger than the broker takes
        /// would stay at the head of the outbox and hold back the events of every other case.
        /// </summary>
        private string Carried(string json, string what)
        {
            var bytes = _context.WireSize(json);
            return bytes <= _context.MaxEventDataBytes
                ? json
                : throw new EngineDataException($"{what} would take {bytes} bytes in its event; an event carries at most {_context.MaxEventDataBytes}.", "DataTooLarge");
        }

        /// <summary>
        /// One counter per command, shared by the whole tree, counts every move made without waiting: an automatic, a
        /// joined or a deadlock transition, and every child entered (docs/WORKFLOW-PLAN.md §5.2). A join is taken from
        /// inside the entry of its step, so a definition whose forks or calls join back at once would otherwise never
        /// return; with the counter it ends as a data error, and nothing of the command is kept.
        /// </summary>
        private void Charge()
        {
            if (!_work.Spend(_context.MaxAutomaticSteps))
            {
                throw new EngineDataException($"More than {_context.MaxAutomaticSteps} moves without waiting in one command.", "AutoCapReached");
            }
        }

        public void Move(Transition transition, Guid? taskId, ManualAction? action)
        {
            if (transition.Trigger is TransitionTrigger.Automatic or TransitionTrigger.Joined or TransitionTrigger.Deadlock)
            {
                Charge();
            }

            var from = _definition.StepOf(Case.Step);
            var to = _definition.StepOf(transition.To);
            _acted = taskId is { } acted ? TaskOf(acted) : null;
            Apply(from.OnExit);
            Apply(transition.Effects);
            _acted = null;

            // What the trigger brought is read by this transition and by nothing that follows it.
            _job = null;
            _votes = null;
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

            if (!Case.IsOpen)
            {
                return;
            }

            // A timer transition without a wait of its own is the one an escalation entry moves the case by.
            foreach (var exit in _definition.ExitsOf(step.Code).Where(exit => exit.Trigger == TransitionTrigger.Timer && exit.Wait is not null))
            {
                var wait = Span(exit.Wait) ?? throw new EngineDataException($"Timer transition '{exit.Code}' has no wait.");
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
            try
            {
                foreach (var child in children)
                {
                    Charge();
                    child.Line(HistoryKind.CaseOpened, line => line.ToStep = child.Case.Step);
                    child.Tell(FactKind.CaseStarted, fact => fact with { ToStep = child.Case.Step });
                    child.Enter(child._definition.StepOf(child.Case.Step));
                    child.Advance();
                }
            }
            finally
            {
                _entering = false;
            }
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
            CloseWork(reason, "CaseClosed");
            CancelChildren(reason, detachedToo: true);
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

        /// <summary>
        /// A moment a period away from another: on the clock, where a day is 24 hours, or on the case's calendar,
        /// where a day of the period is a working day and its hours are working hours (`P1D` is not `PT24H` there).
        /// </summary>
        private DateTime After(DateTime from, IsoPeriod period, bool business) =>
            !business
                ? from + period.Total
                : Calendar.Add(from, period.IsNegative ? -period.Days : period.Days, period.IsNegative ? period.Time.Negate() : period.Time)
                    ?? throw new EngineDataException("The calendar of the case has no working time to count a deadline on.", "DeadlineUnresolved");

        /// <summary>A moment this much time from another: on the clock, or this much working time on the case's calendar.</summary>
        private DateTime After(DateTime from, TimeSpan time, bool business) =>
            !business
                ? from + time
                : Calendar.Add(from, time)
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
                    // A parked row lies with its own case; a kept one with the root, for the whole tree.
                    (kept.IsParked ? _work : _work.Root).Remove(kept);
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

        /// <summary>True when the step the case stands at has a message transition of this name.</summary>
        public bool Awaits(string name) =>
            _definition.ExitsOf(Case.Step).Any(exit => exit.Trigger == TransitionTrigger.Message && exit.Message == name);

        /// <summary>Keeps a message for the tree: any of its cases may take it at a step that waits for it, until it expires.</summary>
        public void Keep(Guid messageId, string name, string payload, MessageDeclaration declaration, DateTime? receivedAt = null) =>
            Shelve(messageId, name, payload, receivedAt ?? _context.Now, _context.Now + (Period(declaration.KeepFor) ?? _context.KeepMessagesFor), parkedFor: null);

        /// <summary>Parks a message for this case alone: it is taken when the case goes on, and it does not expire.</summary>
        public void Park(IncomingMessage message)
        {
            if (!_work.Messages.Any(row => row.ParkedFor == Case.Id && row.MessageId == message.MessageId))
            {
                Shelve(message.MessageId, message.Name, message.Payload.ToJson(), _context.Now, expiresAt: null, parkedFor: Case.Id);
            }
        }

        private void Shelve(Guid messageId, string name, string payload, DateTime receivedAt, DateTime? expiresAt, Guid? parkedFor)
        {
            _work.Add(new KeptMessage
            {
                Id = Guid.NewGuid(),
                MessageId = messageId,
                Name = name,
                CaseId = Case.Id,
                DefinitionKey = Case.DefinitionKey,
                Scope = Case.Scope,
                BusinessKey = Case.BusinessKey,
                Payload = payload,
                ReceivedAt = receivedAt,
                ExpiresAt = expiresAt,
                ParkedFor = parkedFor,
            });
            Line(HistoryKind.MessageKept, line =>
            {
                line.RefId = messageId;
                line.Details = DataValue.MapOf(("name", name)).ToJson();
            });
        }

        /// <summary>
        /// The messages parked for this case, oldest first: the case takes its first eligible transition for each.
        /// One it no longer waits for follows its declaration: kept for the tree like a message nobody awaited,
        /// unless the tree keeps that message already, or dropped.
        /// </summary>
        public void OfferParked()
        {
            foreach (var parked in _work.Messages.Where(row => row.ParkedFor == Case.Id).OrderBy(row => row.ReceivedAt).ToList())
            {
                if (!Case.IsOpen)
                {
                    return;
                }

                if (Receive(parked.Name, parked.MessageId, DataValue.Parse(parked.Payload), parked))
                {
                    Advance();
                    continue;
                }

                _work.Remove(parked);
                var root = _work.Root;
                if (_definition.FindMessage(parked.Name) is { } declaration
                    && declaration.EffectiveWhenNotAwaited != WhenNotAwaited.Refuse
                    && !root.Messages.Any(row => !row.IsParked && row.MessageId == parked.MessageId))
                {
                    For(root).Keep(parked.MessageId, parked.Name, parked.Payload, declaration, parked.ReceivedAt);
                }
            }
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

            foreach (var kept in holder.Messages.Where(message => !message.IsParked).OrderBy(message => message.ReceivedAt).ToList())
            {
                if (!Case.IsOpen)
                {
                    return;
                }

                if (kept.ExpiresAt is { } until && until <= _context.Now)
                {
                    holder.Remove(kept);
                }
                else if (Accepts(kept, out var payload) && Receive(kept.Name, kept.MessageId, payload, kept))
                {
                    // The case moved; the step it entered was offered the rest.
                    return;
                }
            }
        }

        /// <summary>
        /// A kept message is read as a delivery is: by the definition of the case that would take it. A case whose
        /// definition does not declare the name, or declares it with a payload this one does not fit, is no receiver
        /// of it, though a step of it waits for a message of that name.
        /// </summary>
        private bool Accepts(KeptMessage kept, out DataValue payload)
        {
            payload = DataValue.Parse(kept.Payload);
            return Problems(_definition, new IncomingMessage(kept.MessageId, kept.Name, payload), out var declared).Length == 0 && declared is not null;
        }

        /// <summary>
        /// Offers the kept messages of the tree to every case of it that stands at a step waiting for one, the root
        /// first: what a step entry does for the case that entered, done for all. True when a case took one.
        /// </summary>
        public bool OfferTree()
        {
            var root = _work.Root;
            var taken = false;
            foreach (var member in root.Tree().Where(member => member.Case.IsOpen).ToList())
            {
                var names = root.Messages.Where(message => !message.IsParked).Select(message => message.Name).ToHashSet(StringComparer.Ordinal);
                if (!member.Case.IsOpen
                    || !_context.Of(member.Case).Compiled.ExitsOf(member.Case.Step).Any(exit => exit.Trigger == TransitionTrigger.Message && exit.Message is { } name && names.Contains(name)))
                {
                    continue;
                }

                var visit = member.Case.StepVisit;
                var receiver = For(member);
                receiver.OfferKept();
                if (member.Case.StepVisit != visit)
                {
                    receiver.Advance();
                    taken = true;
                }
            }

            return taken;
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
            foreach (var incident in _work.Incidents.Where(known => known.IsOpen).ToList())
            {
                Settle(incident, resolution);
            }

            // The Continue timer belongs to the case, not to the step: it stays, and is cancelled when it fires on a closed case.
            foreach (var timer in _work.Timers.Where(timer => timer.Status is TimerStatus.Pending or TimerStatus.Held or TimerStatus.Failed)
                .Where(timer => timer.Kind != TimerKind.Continue || !Case.IsOpen))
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
            if (block.Multi is { } multi)
            {
                // The voters are fixed when the step is entered. With nobody to vote the step waits for a repair:
                // no single person decides in place of the people the step asks for.
                if (Electorate(block) is { Count: > 0 } people)
                {
                    IssueBallots(step, block, multi, people);
                }
                else
                {
                    Raise(IncidentKind.NobodyResolved, null, null, null);
                }

                return;
            }

            // One task.
            var queue = _definition.FindQueue(block.Queue);
            var candidates = Candidates(block.Actors ?? queue?.Audience);
            if (candidates.Count == 0)
            {
                candidates = Candidates(block.Fallback);
            }

            var task = AddTask(step, block, candidates);
            var assignment = block.EffectiveAssignment(queue is { IsPush: true });
            Guid? holder = assignment switch
            {
                TaskAssignment.Starter => Case.StartedBy,
                TaskAssignment.Direct when candidates is [(CandidateKind.User, var only, _)] => Guid.Parse(only),
                // The person who did the earlier work gets this one too, unless the queue says they hold enough.
                TaskAssignment.Retain when Retained(block) is { } last && Admits(task, last) => last,
                _ => null,
            };
            if (holder is { } single)
            {
                Assign(task, single, HistoryKind.TaskAllocated, assignment == TaskAssignment.Retain ? "Retained" : "Allocated");
            }
            else if (queue is { IsPush: true } && assignment is TaskAssignment.Distribute or TaskAssignment.Retain)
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

        /// <summary>
        /// The people who vote at a multi-person step, in order: everyone its rule names and the members of its groups,
        /// one by one; the people of its fallback when the rule names nobody.
        /// </summary>
        private List<Guid> Electorate(TaskBlock block)
        {
            var people = block.Actors is { } voters ? People(voters, members: true) : [];
            return people.Count == 0 && block.Fallback is { } fallback ? People(fallback, members: true) : people;
        }

        /// <summary>One task per voter, held by that person. A sequential step gives out one task at a time.</summary>
        private void IssueBallots(Step step, TaskBlock block, MultiBlock multi, List<Guid> people)
        {
            var issued = multi.Mode == MultiMode.Sequential ? 1 : people.Count;
            SaveBallot(people, issued, OrderedMap<DataValue>.Empty);
            foreach (var person in people.Take(issued))
            {
                Assign(AddTask(step, block, [(CandidateKind.User, person.ToString("D"), TaskCandidate.AnyScope)]), person, HistoryKind.TaskAllocated, "Allocated");
            }
        }

        /// <summary>True when the person voted in this visit of the step, or holds an open ballot of it other than <paramref name="except"/>.</summary>
        private bool VotesElsewhere(Guid person, WorkTask? except) =>
            _work.Tasks.Any(other => other.Id != except?.Id && other.Step == Case.Step && other.StepVisit == Case.StepVisit
                && (other.Status == WorkTaskStatus.Completed ? other.CompletedBy == person : other.IsOpen && other.Assignee == person));

        /// <summary>
        /// One vote each. True when this ballot is not for the person: they voted in this visit already, they hold
        /// another ballot of it, or they are one of its voters and this ballot was issued to somebody else.
        /// </summary>
        public bool HasOtherBallot(Guid person, WorkTask ballot) =>
            VotesElsewhere(person, ballot)
            || (Ballot().People.Contains(person)
                && !ballot.Candidates.Any(candidate => candidate.Kind == CandidateKind.User && candidate.Value == person.ToString("D")));

        /// <summary>
        /// A task nobody holds any more: it is Ready, and a task the distribution round gives out waits for the round
        /// again. Only the round gives such a task to a person, so without the mark it would wait for ever.
        /// </summary>
        public void Free(WorkTask task)
        {
            task.Status = WorkTaskStatus.Ready;
            task.Assignee = null;
            task.AssignedAt = null;
            task.AwaitsAllocation = _definition.FindQueue(task.QueueCode) is { IsPush: true }
                && _definition.FindStep(task.Step)?.Task is { } block
                && block.EffectiveAssignment(true) is TaskAssignment.Distribute or TaskAssignment.Retain;
            task.Version++;
        }

        /// <summary>
        /// Gives a waiting task to the person its queue's strategy picks; false when nobody is free.
        /// <paramref name="except"/>: the person the task was just taken from, who is not asked now.
        /// </summary>
        public bool Distribute(WorkTask task, Guid? except = null)
        {
            if (_definition.FindStep(task.Step)?.Task is not { } block || _definition.FindQueue(task.QueueCode) is not { IsPush: true } queue)
            {
                return false;
            }

            var people = People(block.Actors ?? queue.Audience, task, members: true);
            if (people.Count == 0 && block.Fallback is { } fallback)
            {
                people = People(fallback, task, members: true);
            }

            if (except is { } gone)
            {
                people.Remove(gone);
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
            _definition.FindQueue(task.QueueCode) is not { CapacityPerPerson: { } limit } queue
            || Loads(queue.Code).GetValueOrDefault(person).Held < limit;

        /// <summary>
        /// What each person has of a queue: what the store knew when the command began, and what this command has
        /// given out since, in this case and in the others of its tree.
        /// </summary>
        private Dictionary<Guid, QueueLoad> Loads(string queueCode)
        {
            var loads = _context.Workload.GetValueOrDefault(Distribution.QueueKey(Case.DefinitionKey, queueCode)) is { } stored
                ? new Dictionary<Guid, QueueLoad>(stored)
                : [];
            foreach (var given in _work.Root.Tree()
                .SelectMany(member => member.Tasks)
                .Where(task => task.QueueCode == queueCode && task.DefinitionKey == Case.DefinitionKey
                    && task.Status == WorkTaskStatus.Reserved && task.AssignedAt == _context.Now && task.Assignee is not null))
            {
                var before = loads.GetValueOrDefault(given.Assignee!.Value);
                loads[given.Assignee.Value] = new QueueLoad(before.Held + 1, _context.Now);
            }

            return loads;
        }

        /// <summary>
        /// The person a <c>retain</c> task goes to: the last one who acted in the step it names, in this case or in
        /// another of its tree; with no step named, the last one who acted in this case or in the root.
        /// </summary>
        private Guid? Retained(TaskBlock block)
        {
            // The ledger of the tree is on the root: a branch that is finished, and no longer loaded, still counts.
            // A row written before the ledger moved there keeps a list by step code of its own.
            var read = new[] { (_work.Root, Key: block.RetainFrom is { } named ? LedgerKey(named) : LastActor) }
                .Concat(new[] { _work }.Concat(_work.Root.Tree().Where(other => other != _work)).Select(member => (member, Key: block.RetainFrom ?? LastActor)));
            foreach (var (member, key) in read)
            {
                if (DataValue.Parse(member.Case.StepActors).Find(key)?.AsList() is { Count: > 0 } people
                    && people[^1] is DataText text
                    && Guid.TryParse(text.Value, out var person))
                {
                    return person;
                }
            }

            return null;
        }

        /// <summary>The key of a step of this case's definition in the ledger of the tree.</summary>
        private string LedgerKey(string step) => Case.DefinitionKey + "/" + step;

        /// <summary>
        /// True when the person took a manual action at the step, or someone took it for them, anywhere in the tree.
        /// The ledger is kept on the root, so the work of a branch that is finished still counts.
        /// </summary>
        private bool ActedAt(string step, Guid person)
        {
            var id = DataValue.Of(person.ToString("D"));
            return DataValue.Parse(_work.Root.Case.StepActors).Find(LedgerKey(step))?.AsList()?.Contains(id) == true
                // Written before the ledger moved to the root: a list by step code on the case's own row.
                || _work.Root.Tree().Any(member => DataValue.Parse(member.Case.StepActors).Find(step)?.AsList()?.Contains(id) == true);
        }

        /// <summary>One task of the step with its candidates, its due time and the timers of its escalation chain.</summary>
        private WorkTask AddTask(Step step, TaskBlock block, List<(CandidateKind Kind, string Value, string Scope)> candidates)
        {
            var task = new WorkTask
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                DefinitionKey = Case.DefinitionKey,
                Step = step.Code,
                StepVisit = Case.StepVisit,
                TitleEn = TextLimits.Cut(Render(block.Title.En)),
                TitleAr = TextLimits.Cut(Render(block.Title.Ar)),
                QueueCode = block.Queue,
                Status = WorkTaskStatus.Ready,
                HolderOnly = block.EffectiveHolderOnly,
                DueAt = Due(block),
                Priority = Case.Priority,
                CreatedAt = _context.Now,
            };
            foreach (var (kind, value, at) in candidates)
            {
                task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value, Scope = at });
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
            var input = block.Input.OrEmpty()
                .Select(entry => KeyValuePair.Create(entry.Key, Leaving(entry.Value, scope)))
                .ToOrderedMap();
            var job = new WorkJob
            {
                Id = Guid.NewGuid(),
                CaseId = Case.Id,
                Step = step.Code,
                StepVisit = Case.StepVisit,
                JobType = block.Type,
                Input = Carried(new DataMap(input).ToJson(), $"The input of job '{step.Code}'"),
                Status = WorkJobStatus.Ready,
                Attempt = 1,
                RetriesLeft = block.Retries ?? _context.JobRetries,
                CreatedAt = _context.Now,
            };
            _work.Add(job);
            Offer(job);
        }

        private DateTime? Due(TaskBlock block) =>
            Span(block.Sla) is { } period
                ? After(block.EffectiveSlaFrom == SlaFrom.CaseStart ? Case.StartedAt : _context.Now, period, block.EffectiveBusinessTime)
                : null;

        /// <summary>The value of a setting as the definition of the case reads it: for its owner, at the scope of the tree.</summary>
        private DataValue? Setting(string key) =>
            _context.Settings.GetValueOrDefault(Case.DefinitionId)?.GetValueOrDefault(key);

        /// <summary>A duration on the clock, a day counted as 24 hours: a job's timeout and backoff, how long a message is kept.</summary>
        private TimeSpan? Period(DurationSpec? spec) => Span(spec)?.Total;

        /// <summary>
        /// A duration as written, as a field holds it, or as a setting gives it; none when nothing is written. Its
        /// days stay days: what a day is, is decided where the period is counted.
        /// </summary>
        private IsoPeriod? Span(DurationSpec? spec)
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

        private string Render(string text)
        {
            if (!TitleTemplate.TryParse(text, out var template))
            {
                return text;
            }

            var scope = Scope();
            return string.Concat(template.Parts.Select(part => part switch
            {
                TitleText plain => plain.Text,
                // The validator refuses such a title (WF010); a version published before that rule is masked here.
                TitlePlaceholder placeholder when Secret(placeholder.Path) is not null => "***",
                TitlePlaceholder placeholder => RuleEvaluator.Read(placeholder.Path, scope) switch
                {
                    DataText value => value.Value,
                    null => string.Empty,
                    var other => other.ToJson(),
                },
                _ => string.Empty,
            }));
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

        /// <summary>The titles of the open tasks of the step are rendered again: a variable they show may have changed.</summary>
        public void Retitle()
        {
            if (!Case.IsOpen || _definition.StepOf(Case.Step).Task is not { } block)
            {
                return;
            }

            foreach (var task in _work.Tasks.Where(task => task.IsOpen && task.Step == Case.Step && task.StepVisit == Case.StepVisit))
            {
                var (english, arabic) = (TextLimits.Cut(Render(block.Title.En)), TextLimits.Cut(Render(block.Title.Ar)));
                if (english != task.TitleEn || arabic != task.TitleAr)
                {
                    task.TitleEn = english;
                    task.TitleAr = arabic;
                    task.Version++;
                }
            }
        }

        /// <summary>The inputs as JSON for history, with the values of sensitive variables hidden.</summary>
        public string Masked(OrderedMap<DataValue> values) =>
            new DataMap(values
                .Select(entry => KeyValuePair.Create(entry.Key, _definition.FindVariable(entry.Key) is { EffectiveSensitive: true } ? DataValue.Of("***") : entry.Value))
                .ToOrderedMap()).ToJson();

        private void Apply(ValueList<Effect>? effects)
        {
            foreach (var effect in effects.OrEmpty())
            {
                var scope = Scope();
                switch (effect)
                {
                    case SetVariablesEffect set:
                        foreach (var entry in set.Set)
                        {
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
                        var payload = signal.Payload
                            .Select(entry => KeyValuePair.Create(entry.Key, Leaving(entry.Value, scope)))
                            .ToOrderedMap();
                        var carried = Carried(new DataMap(payload).ToJson(), $"The payload of signal '{signal.Type}'");
                        Tell(FactKind.SignalRaised, fact => fact with { SignalType = signal.Type, PayloadJson = carried });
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

        /// <summary>`step.votes.*`: the votes each action of the step has, none included.</summary>
        private DataMap Tally(OrderedMap<DataValue> votes)
        {
            var tally = OrderedMap<DataValue>.Empty;
            foreach (var exit in _definition.ExitsOf(Case.Step).Where(exit => exit.IsTaskAction))
            {
                tally = tally.Set(exit.Code, DataValue.Of((decimal)Votes(votes, exit.Code)));
            }

            return new DataMap(tally);
        }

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
            Remember(actor, task.DelegatedBy);
            votes = votes.Set(transition.Code, DataValue.Of((decimal)(Votes(votes, transition.Code) + 1)));
            SaveBallot(people, issued, votes);

            if (Votes(votes, transition.Code) >= Needed(multi.Completion.Find(transition.Code) ?? CompletionRule.Any, people.Count))
            {
                Take(action.Inputs);
                _votes = Tally(votes);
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
                Assign(AddTask(step, block, [(CandidateKind.User, next.ToString("D"), TaskCandidate.AnyScope)]), next, HistoryKind.TaskAllocated, "Allocated");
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
            _votes = Tally(votes);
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
                    if (Voting() is not null)
                    {
                        // A ballot goes to people, never to a group: everyone who may take it is named, and none of them votes twice.
                        candidates = [.. (entry.To is { } others ? People(others, task, members: true) : [])
                            .Where(person => !HasOtherBallot(person, task))
                            .Select(person => (CandidateKind.User, person.ToString("D"), TaskCandidate.AnyScope))];
                    }

                    candidates.RemoveAll(candidate => candidate.Kind == CandidateKind.User && voters.Contains(Guid.Parse(candidate.Value)));

                    // A person the step has no action for would hold a task they cannot finish: they are not named,
                    // and with nobody left the entry is skipped and the task stays where it is.
                    candidates.RemoveAll(candidate => candidate.Kind == CandidateKind.User && HasNoAction(Guid.Parse(candidate.Value)));
                    if (candidates.Count == 0)
                    {
                        Skipped();
                        break;
                    }

                    var previous = task.Assignee;
                    foreach (var gone in task.Candidates.Where(old => !candidates.Contains((old.Kind, old.Value, old.Scope))).ToList())
                    {
                        task.Candidates.Remove(gone);
                    }

                    foreach (var (kind, value, at) in candidates.Where(added => !task.Candidates.Any(old => old.Kind == added.Kind && old.Value == added.Value && old.Scope == added.Scope)).ToList())
                    {
                        task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value, Scope = at });
                    }

                    task.Status = WorkTaskStatus.Ready;
                    task.Assignee = null;
                    task.AssignedAt = null;
                    task.DelegatedBy = null;
                    // The escalation named who takes the task now: it is offered to them, and the distribution round,
                    // which knows the people of the queue only, leaves it alone.
                    task.AwaitsAllocation = false;
                    task.Version++;
                    Escalated();
                    if (candidates is [(CandidateKind.User, var only, _)])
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

            // One vote each: a person who voted in this visit, or holds a ballot of it, takes no other.
            if (Voting() is not null && VotesElsewhere(person, null))
            {
                return true;
            }

            var actions = _definition.ExitsOf(Case.Step).Where(exit => exit.IsTaskAction).ToList();
            return actions.Count > 0 && actions.All(exit => exit.Rights is { } rights
                && ((rights.EffectiveNotStarter && Case.StartedBy == person)
                    || rights.NotActorOf.OrEmpty().Any(step => ActedAt(step, person))));
        }

        /// <summary>
        /// A person who would hold a task of this step and could do nothing with it: `rights.allow` of every task
        /// action names other people, or the separation of duties refuses it. The task is not handed to them.
        /// </summary>
        public bool HasNoAction(Actor person) => HasNoAction(person.Id, rule => Matches(rule, person));

        /// <summary>The same for a person the engine knows by the directory only: the groups of the rule are read one by one.</summary>
        public bool HasNoAction(Guid person) => HasNoAction(person, rule => People(rule, null, members: true).Contains(person));

        // A rule that names a permission is not judged: what another person may do in the caller's systems is not
        // known here, so such a person is taken as able.
        private bool HasNoAction(Guid person, Func<ActorRule, bool> matches)
        {
            var actions = _definition.ExitsOf(Case.Step).Where(exit => exit.IsTaskAction).ToList();
            return actions.Count > 0 && actions.All(exit => exit.Rights is { } rights
                && ((rights.Allow is { Permission: null } allow && !matches(allow))
                    || (rights.EffectiveNotStarter && Case.StartedBy == person)
                    || rights.NotActorOf.OrEmpty().Any(step => ActedAt(step, person))));
        }

        /// <summary>Gives the task to a person, who holds it and is one of its candidates from then on.</summary>
        public void Hand(WorkTask task, Guid person, HistoryKind kind, string cause, string? note)
        {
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
            Tell(FactKind.TaskAssigned, fact => fact with { Task = task, Subject = person, Cause = cause });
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

            // While the transition is chosen and taken, `job.result.*` reads what the job answered.
            _job = DataValue.MapOf(("result", result), ("errorCode", DataValue.Null));
            try
            {
                var scope = Scope();
                var transition = _definition.ExitsOf(job.Step)
                    .FirstOrDefault(exit => exit.Trigger == TransitionTrigger.JobCompleted && RuleEvaluator.Holds(exit.Condition, scope))
                    ?? throw new EngineDataException($"No 'jobCompleted' transition of step '{job.Step}' holds.", "NoEligibleTransition");
                Move(transition, null, null);
            }
            finally
            {
                _job = null;
            }

            Advance();
        }

        /// <summary>An attempt failed: a transition takes the failure, another attempt is planned, or the job stops as an incident.</summary>
        public void Fail(WorkJob job, string errorCode, string? message, bool retry)
        {
            job.ErrorCode = errorCode;
            job.LastError = TextLimits.CutOrNull(message);
            job.Parked = null;
            job.Version++;
            Line(HistoryKind.JobAttemptFailed, line =>
            {
                line.RefId = job.Id;
                line.Details = DataValue.MapOf(("attempt", job.Attempt), ("errorCode", errorCode)).ToJson();
            });

            // While the failure is settled, `job.errorCode` reads the code of the failed attempt.
            _job = DataValue.MapOf(("result", DataValue.Null), ("errorCode", errorCode));
            try
            {
                Settle(job, errorCode, retry);
            }
            finally
            {
                _job = null;
            }
        }

        private void Settle(WorkJob job, string errorCode, bool retry)
        {
            var scope = Scope();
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
                Move(transition, null, null);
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
            job.LastError = TextLimits.CutOrNull(message) ?? job.LastError;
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
            Suspended ? Result.Failure(WorkflowErrors.Case.Suspended) : Guarded(command);

        public void Hold(string reason)
        {
            Case.Status = CaseStatus.Suspended;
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

            Line(HistoryKind.CaseSuspended, line => line.CommentText = reason);
            Tell(FactKind.CaseSuspended, fact => fact with { Reason = reason });
        }

        public void Unhold(string? reason)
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

            Line(HistoryKind.CaseResumed, line => line.CommentText = reason);
            Tell(FactKind.CaseResumed, fact => fact);
        }

        /// <summary>
        /// Gives the case its Continue timer, due now: the case goes on in a command of its own. A case has at most
        /// one that is pending or held, so asking twice changes nothing.
        /// </summary>
        public void ArmContinue()
        {
            if (_work.Timers.FirstOrDefault(timer => timer.Kind == TimerKind.Continue && (timer.IsPending || timer.IsHeld)) is { } armed)
            {
                armed.Status = TimerStatus.Pending;
                armed.DueAt = _context.Now;
                armed.RemainingSeconds = null;
                armed.Version++;
                return;
            }

            AddTimer(TimerKind.Continue, Guid.NewGuid().ToString("N"), null, _context.Now);
        }

        /// <summary>
        /// The case goes on: the outcome that waited on its job, the messages parked for it, the kept messages its
        /// step waits for, then whatever is automatic.
        /// </summary>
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
                OfferParked();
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

            // The ledger of the tree is on the root, by `<definition key>/<step>`: the steps of this definition are
            // renamed once, by the topmost case of the definition (its branches share it).
            if (_work.Parent?.Case.DefinitionKey != Case.DefinitionKey
                && DataValue.Parse(_work.Root.Case.StepActors).AsMap() is { Count: > 0 } tree)
            {
                var prefix = Case.DefinitionKey + "/";
                var renamed = OrderedMap<DataValue>.Empty;
                foreach (var (key, people) in tree)
                {
                    renamed = renamed.Set(key.StartsWith(prefix, StringComparison.Ordinal) ? prefix + move.StepOf(key[prefix.Length..]) : key, people);
                }

                For(_work.Root).Case.StepActors = new DataMap(renamed).ToJson();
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
                open.Details = TextLimits.CutOrNull(text) ?? open.Details;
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
                Details = TextLimits.CutOrNull(text),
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
                    when incident.RefId is null && Case.IsOpen && _definition.StepOf(Case.Step) is { Task: { Multi: { } voting } ballots } stood && Ballot().People.Count == 0:
                    // The step had nobody to vote when it was entered: its voters are looked for again.
                    if (Electorate(ballots) is not { Count: > 0 } electorate)
                    {
                        return Result.Failure(WorkflowErrors.Incident.StillFailing);
                    }

                    IssueBallots(stood, ballots, voting, electorate);
                    Settle(incident, "Repaired");
                    return Result.Success();

                case IncidentKind.NobodyResolved
                    when incident.RefId is { } taskId && TaskOf(taskId) is { IsOpen: true } task && _definition.StepOf(task.Step).Task is { } block:
                    var candidates = Candidates(block.Actors ?? _definition.FindQueue(block.Queue)?.Audience);
                    if (candidates.Count == 0)
                    {
                        candidates = Candidates(block.Fallback);
                    }

                    if (candidates.Count == 0)
                    {
                        return Result.Failure(WorkflowErrors.Incident.StillFailing);
                    }

                    foreach (var (kind, value, at) in candidates.Where(added => !task.Candidates.Any(old => old.Kind == added.Kind && old.Value == added.Value && old.Scope == added.Scope)).ToList())
                    {
                        task.Candidates.Add(new TaskCandidate { Kind = kind, Value = value, Scope = at });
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
            }

            Settle(incident, "Resolved");
            if (incident.Kind == IncidentKind.MoveFailed && Case.Status == CaseStatus.Running)
            {
                // What the data error stopped is tried again: the outcome that waits on the job, the messages parked
                // for the case, then whatever is automatic. A cause that is still there refuses the repair, and the
                // incident stays open.
                Continue();
            }

            return Result.Success();
        }

        public static bool IsCandidate(WorkTask task, Actor actor)
        {
            var id = actor.Id.ToString("D");
            return task.Candidates.Any(candidate => candidate.Kind switch
            {
                CandidateKind.User => candidate.Value == id,
                CandidateKind.Group => actor.In(candidate.Value, candidate.Scope),
                CandidateKind.Permission => actor.Permissions.Contains(candidate.Value),
                _ => false,
            });
        }

        /// <summary>The scope a group of the rule is matched at: the case's own when the rule is `scoped`.</summary>
        private string ScopeOf(ActorRule rule) => rule.EffectiveScoped ? Case.Scope : TaskCandidate.AnyScope;

        /// <summary>The people of a group of a rule: for a rule that is `scoped`, the members at the case's scope or at `*`.</summary>
        private IEnumerable<Guid> MembersOf(ActorRule rule, string group)
        {
            if (!rule.EffectiveScoped || _context.MembersAt is not { } byScope)
            {
                return _context.Members.GetValueOrDefault(group) ?? [];
            }

            IEnumerable<Guid> here = byScope.GetValueOrDefault(group + "|" + Case.Scope) ?? [];
            return Case.Scope == Definition.DefaultScope
                ? here
                : here.Concat(byScope.GetValueOrDefault(group + "|" + Definition.DefaultScope) ?? []).Distinct().Order();
        }

        public bool Matches(ActorRule rule, Actor actor) =>
            People(rule).Contains(actor.Id)
            || rule.Groups.OrEmpty().Any(group => actor.In(group.Qualified(_definition.Owner), ScopeOf(rule)))
            || (rule.Permission is { } permission && actor.Permissions.Contains(permission));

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

            return !rights.NotActorOf.OrEmpty().Any(step => ActedAt(step, actor.Id));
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

        /// <summary>
        /// Writes the person who took a manual action, and the person they took it for, into the ledger of the tree,
        /// under the current step. The ledger is on the root: `notActorOf`, `retain` and `retainFrom` read it from
        /// any case of the tree, whatever became of the case the action was taken in.
        /// </summary>
        public void Remember(Actor actor, Guid? onBehalfOf = null)
        {
            var root = For(_work.Root).Case;
            var ledger = DataValue.Parse(root.StepActors).AsMap() ?? OrderedMap<DataValue>.Empty;
            var id = DataValue.Of(actor.Id.ToString("D"));
            DataValue[] named = onBehalfOf is { } principal && principal != actor.Id ? [DataValue.Of(principal.ToString("D")), id] : [id];
            var key = LedgerKey(Case.Step);
            var people = (ledger.Find(key)?.AsList()).OrEmpty().Where(known => !named.Contains(known)).Concat(named).TakeLast(50);
            root.StepActors = new DataMap(ledger.Set(key, DataValue.ListOf(people)).Set(LastActor, DataValue.ListOf([id]))).ToJson();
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

        private List<(CandidateKind Kind, string Value, string Scope)> Candidates(ActorRule? rule, WorkTask? task = null)
        {
            var candidates = new List<(CandidateKind, string, string)>();
            if (rule is null)
            {
                return candidates;
            }

            candidates.AddRange(People(rule, task).Select(person => (CandidateKind.User, person.ToString("D"), TaskCandidate.AnyScope)));
            candidates.AddRange(rule.Groups.OrEmpty().Select(group => (CandidateKind.Group, group.Qualified(_definition.Owner), ScopeOf(rule))));
            if (rule.Permission is { } permission)
            {
                candidates.Add((CandidateKind.Permission, permission, TaskCandidate.AnyScope));
            }

            return candidates;
        }

        private static void Add(List<Guid> into, DataValue? value)
        {
            foreach (var item in value is DataList list ? list.Items : [value ?? DataValue.Null])
            {
                if (item is DataText text && Guid.TryParse(text.Value, out var id) && !into.Contains(id))
                {
                    into.Add(id);
                }
            }
        }

        /// <summary>
        /// The people whose manager a rule asks for. One whose links the context does not hold is noted there: the
        /// caller loads them and asks again (a rule can name a person through the data of the case).
        /// </summary>
        public List<Guid> Subjects(ManagerOf managerOf, WorkTask? task = null)
        {
            var subjects = new List<Guid>();
            Add(subjects, managerOf.Of switch
            {
                StarterSubject when Case.StartedBy is { } starter => DataValue.Of(starter.ToString("D")),
                HolderSubject when task?.Assignee is { } held => DataValue.Of(held.ToString("D")),
                ReferenceSubject reference => RuleEvaluator.Read(reference.Path, Scope()),
                _ => null,
            });
            foreach (var subject in subjects)
            {
                _context.MissManagersOf(subject);
            }

            return subjects;
        }

        /// <summary>
        /// The people a rule names one by one, in order: its users as written, the manager it asks for, the starter.
        /// With a task, `holder` means the person who holds it, or its named candidates while nobody does.
        /// </summary>
        private List<Guid> People(ActorRule rule, WorkTask? task = null, bool members = false)
        {
            var people = new List<Guid>();
            var scope = Scope();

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
                var subjects = Subjects(managerOf, task);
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
                foreach (var member in rule.Groups.OrEmpty()
                    .SelectMany(group => MembersOf(rule, group.Qualified(_definition.Owner)))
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

        /// <summary>A fact takes the next number of its own topic, so a reader of one topic sees no gap (§6.2).</summary>
        public void Tell(FactKind kind, Func<EngineFact, EngineFact> fill)
        {
            var seq = FactStreams.Of(kind) switch
            {
                FactStream.Tasks => ++Case.TaskEventSeq,
                FactStream.Jobs => ++Case.JobEventSeq,
                _ => ++Case.EventSeq,
            };
            _work.Add(fill(new EngineFact(kind, seq, _context.Now)));
        }
    }
}
