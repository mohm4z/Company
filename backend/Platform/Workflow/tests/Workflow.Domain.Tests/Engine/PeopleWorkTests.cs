using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>Several people on one step, the escalation chain of a task, and a task that changes hands.</summary>
public sealed class PeopleWorkTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor First = Actor.Of(Guid.Parse("a1111111-1111-1111-1111-111111111111"));
    private static readonly Actor Second = Actor.Of(Guid.Parse("a2222222-2222-2222-2222-222222222222"));
    private static readonly Actor Third = Actor.Of(Guid.Parse("a3333333-3333-3333-3333-333333333333"));
    private static readonly Actor Clerk = Actor.Of(Guid.Parse("c1111111-1111-1111-1111-111111111111"), "buying:CLERKS");
    private static readonly Actor Colleague = Actor.Of(Guid.Parse("c2222222-2222-2222-2222-222222222222"), "buying:CLERKS");
    private static readonly Actor Supervisor = Actor.Of(Guid.Parse("c3333333-3333-3333-3333-333333333333"), "buying:SUPERVISORS");
    private static readonly Guid Boss = Guid.Parse("c4444444-4444-4444-4444-444444444444");
    private static readonly Guid DefinitionId = Guid.NewGuid();

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document));
        return new CompiledDefinition(parsed.Document);
    }

    private static EngineContext At(CompiledDefinition definition, TimeSpan later = default) => new()
    {
        Definition = definition,
        DefinitionId = DefinitionId,
        DefinitionVersion = 1,
        Now = Now + later,
        Managers = [new ManagerLink(Clerk.Id, "buying", "line", Boss)],
    };

    private static CaseWork Start(CompiledDefinition definition)
    {
        var started = CaseEngine.Start(At(definition), new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static void Vote(CompiledDefinition definition, CaseWork work, Actor voter, string action, string? note = null)
    {
        var inputs = note is null ? OrderedMap<DataValue>.Empty : OrderedMap.Of(("note", DataValue.Of(note)));
        var task = work.Tasks.Single(task => task.IsOpen && task.Assignee == voter.Id);
        var voted = CaseEngine.Complete(At(definition), work, task.Id, voter, new ManualAction(action, inputs));
        Assert.True(voted.IsSuccess, string.Join("; ", voted.Errors));
    }

    private static void Fire(CompiledDefinition definition, CaseWork work, int entry, TimeSpan at)
    {
        var timer = work.Timers.Single(timer => timer.Kind == TimerKind.Escalation && timer.Ref == entry.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(Now + at, timer.DueAt);
        Assert.True(CaseEngine.FireTimer(At(definition, at), work, timer.Id).IsSuccess);
        Assert.Equal(TimerStatus.Fired, timer.Status);
    }

    [Fact]
    public void every_voter_gets_a_task_and_the_step_waits_until_a_rule_is_met()
    {
        var committee = Compile(SampleDocuments.Committee);
        var work = Start(committee);

        Assert.Equal("VOTE", work.Case.Step);
        Assert.Equal([First.Id, Second.Id, Third.Id], work.Tasks.Select(task => task.Assignee));
        Assert.All(work.Tasks, task => Assert.Equal(WorkTaskStatus.Reserved, task.Status));

        // Nobody votes for another: the task of one voter is not the task of the next.
        var foreign = CaseEngine.Complete(At(committee), work, work.Tasks[0].Id, Second, new ManualAction("APPROVE", OrderedMap<DataValue>.Empty));
        Assert.Equal(WorkflowErrors.Task.NotHolder, Assert.Single(foreign.Errors));

        Vote(committee, work, First, "APPROVE", "fine by me");
        Vote(committee, work, Second, "APPROVE");

        // Two of three agreed: the votes are written down, the case has not moved and no variable changed.
        Assert.Equal(("VOTE", true), (work.Case.Step, work.Case.IsOpen));
        Assert.Equal(2, work.History.Count(line => line.Kind == HistoryKind.VoteRecorded));
        Assert.DoesNotContain("fine by me", work.Case.Data, StringComparison.Ordinal);
        Assert.Contains("fine by me", work.Tasks[0].Inputs, StringComparison.Ordinal);

        Vote(committee, work, Third, "APPROVE", "agreed");

        Assert.Equal((CaseStatus.Completed, "APPROVED"), (work.Case.Status, work.Case.Outcome));
        Assert.Contains("agreed", work.Case.Data, StringComparison.Ordinal);
        Assert.Equal("{}", work.Case.Participants);
        Assert.Equal(3, work.Facts.Count(fact => fact.Kind == FactKind.TaskCompleted));
    }

    [Fact]
    public void enough_refusals_end_the_vote_and_a_split_vote_takes_the_way_out()
    {
        var committee = Compile(SampleDocuments.Committee);
        var refused = Start(committee);
        Vote(committee, refused, First, "REJECT");
        Vote(committee, refused, Third, "REJECT");

        Assert.Equal((CaseStatus.Completed, "REJECTED"), (refused.Case.Status, refused.Case.Outcome));
        Assert.Equal(WorkTaskStatus.Cancelled, refused.Tasks.Single(task => task.Assignee == Second.Id).Status);

        // One approval, one refusal, one approval: not all agreed and not two refused. Nobody is left to vote.
        var split = Start(committee);
        Vote(committee, split, First, "APPROVE");
        Vote(committee, split, Second, "REJECT");
        Assert.True(split.Case.IsOpen);
        Vote(committee, split, Third, "APPROVE");

        Assert.Equal((CaseStatus.Completed, "SPLIT"), (split.Case.Status, split.Case.Outcome));
        Assert.Equal("deadlock", split.History.Last(line => line.Kind == HistoryKind.StepChanged).TriggerKind);
    }

    [Fact]
    public void a_sequential_vote_asks_one_person_at_a_time()
    {
        var committee = Compile(SampleDocuments.Committee.Replace("\"parallel\"", "\"sequential\"", StringComparison.Ordinal));
        var work = Start(committee);

        Assert.Equal(First.Id, Assert.Single(work.Tasks).Assignee);
        Vote(committee, work, First, "APPROVE");
        Assert.Equal(Second.Id, Assert.Single(work.Tasks, task => task.IsOpen).Assignee);
        Vote(committee, work, Second, "REJECT");
        Assert.Equal(Third.Id, Assert.Single(work.Tasks, task => task.IsOpen).Assignee);
        Vote(committee, work, Third, "REJECT");

        Assert.Equal((CaseStatus.Completed, "REJECTED"), (work.Case.Status, work.Case.Outcome));
        Assert.Equal(3, work.Tasks.Count);
    }

    [Fact]
    public void the_escalation_chain_reminds_notifies_reassigns_and_moves()
    {
        var signOff = Compile(SampleDocuments.SignOff);
        var work = Start(signOff);
        var task = Assert.Single(work.Tasks);
        Assert.Equal(Now.AddDays(1), task.DueAt);
        Assert.Equal(4, work.Timers.Count(timer => timer.Kind == TimerKind.Escalation));
        Assert.True(CaseEngine.Claim(At(signOff), work, task.Id, Clerk).IsSuccess);

        // Four hours before the due time the holder is reminded.
        Fire(signOff, work, 0, TimeSpan.FromHours(20));
        var reminder = work.Facts.Single(fact => fact.Kind == FactKind.NotificationRequested);
        Assert.Equal(("task-due-soon", Clerk.Id), (reminder.Template, Assert.Single(reminder.Recipients)));

        // At the due time the manager of the holder is told.
        Fire(signOff, work, 1, TimeSpan.FromDays(1));
        var notice = work.Facts.Last(fact => fact.Kind == FactKind.NotificationRequested);
        Assert.Equal(("task-overdue", Boss), (notice.Template, Assert.Single(notice.Recipients)));

        // A day late the task is taken from the holder and offered to the supervisors.
        Fire(signOff, work, 2, TimeSpan.FromDays(2));
        Assert.Equal((WorkTaskStatus.Ready, null), (task.Status, task.Assignee));
        Assert.Equal((CandidateKind.Group, "buying:SUPERVISORS"), (Assert.Single(task.Candidates).Kind, task.Candidates.Single().Value));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Claim(At(signOff, TimeSpan.FromDays(2)), work, task.Id, Clerk).Errors));
        Assert.True(CaseEngine.Claim(At(signOff, TimeSpan.FromDays(2)), work, task.Id, Supervisor).IsSuccess);
        Assert.Equal(3, work.History.Count(line => line.Kind == HistoryKind.TaskEscalated));
        Assert.Equal(["notify", "notify", "reassign"], work.Facts.Where(fact => fact.Kind == FactKind.TaskEscalated).Select(fact => fact.Action));

        // Two days late the case leaves the step for the director.
        Fire(signOff, work, 3, TimeSpan.FromDays(3));
        Assert.Equal(("DIRECTOR", WorkTaskStatus.Cancelled), (work.Case.Step, task.Status));
        Assert.Equal("buying:DIRECTORS", work.Tasks.Single(open => open.IsOpen).Candidates.Single().Value);
    }

    [Fact]
    public void an_entry_that_reaches_nobody_is_skipped_and_a_finished_task_is_not_escalated()
    {
        var signOff = Compile(SampleDocuments.SignOff);
        var work = Start(signOff);
        var task = Assert.Single(work.Tasks);

        // Nobody holds the task and its candidates are a group: the reminder has nobody to name.
        Fire(signOff, work, 0, TimeSpan.FromHours(20));
        Assert.Equal(HistoryKind.TimerSkipped, work.History[^1].Kind);
        Assert.DoesNotContain(work.Facts, fact => fact.Kind is FactKind.NotificationRequested or FactKind.TaskEscalated);

        Assert.True(CaseEngine.Complete(At(signOff, TimeSpan.FromHours(21)), work, task.Id, Clerk, new ManualAction("DONE", OrderedMap<DataValue>.Empty)).IsSuccess);
        Assert.Equal(CaseStatus.Completed, work.Case.Status);
        Assert.DoesNotContain(work.Timers, timer => timer.IsPending);
    }

    [Fact]
    public void a_task_is_delegated_by_its_holder_and_reassigned_by_an_administrator()
    {
        var signOff = Compile(SampleDocuments.SignOff);
        var work = Start(signOff);
        var task = Assert.Single(work.Tasks);

        // Only the holder delegates, and not to themselves.
        Assert.Equal(WorkflowErrors.Task.NotHolder, Assert.Single(CaseEngine.Delegate(At(signOff), work, task.Id, Clerk, Colleague, null).Errors));
        Assert.True(CaseEngine.Claim(At(signOff), work, task.Id, Clerk).IsSuccess);
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Delegate(At(signOff), work, task.Id, Clerk, Clerk, null).Errors));

        Assert.True(CaseEngine.Delegate(At(signOff), work, task.Id, Clerk, Requester, "on leave").IsSuccess);
        Assert.Equal((Requester.Id, Clerk.Id, WorkTaskStatus.Reserved), (task.Assignee, task.DelegatedBy, task.Status));
        Assert.Equal((HistoryKind.TaskDelegated, Requester.Id, "on leave"), (work.History[^1].Kind, work.History[^1].Subject, work.History[^1].CommentText));
        Assert.Equal("Delegated", work.Facts.Last(fact => fact.Kind == FactKind.TaskAssigned).Cause);
        Assert.Equal(WorkflowErrors.Task.NotHolder, Assert.Single(
            CaseEngine.Complete(At(signOff), work, task.Id, Clerk, new ManualAction("DONE", OrderedMap<DataValue>.Empty)).Errors));

        // An administrator needs a reason, and may name a person or nobody.
        var noReason = CaseEngine.Reassign(At(signOff), work, task.Id, Supervisor, Colleague, " ");
        Assert.Equal(("Workflow.Action.InputsInvalid", "reason"), (Assert.Single(noReason.Errors).Code, noReason.Errors[0].Field));
        Assert.True(CaseEngine.Reassign(At(signOff), work, task.Id, Supervisor, Colleague, "back at the desk").IsSuccess);
        Assert.Equal((Colleague.Id, null), (task.Assignee, task.DelegatedBy));
        Assert.Equal((HistoryKind.TaskReassigned, "back at the desk"), (work.History[^1].Kind, work.History[^1].CommentText));

        Assert.True(CaseEngine.Reassign(At(signOff), work, task.Id, Supervisor, null, "anyone may take it").IsSuccess);
        Assert.Equal((WorkTaskStatus.Ready, null), (task.Status, task.Assignee));
        Assert.Equal("Reassigned", work.Facts.Last(fact => fact.Kind == FactKind.TaskReleased).Cause);

        Assert.True(CaseEngine.Complete(At(signOff), work, task.Id, Colleague, new ManualAction("DONE", OrderedMap<DataValue>.Empty)).IsSuccess);
        Assert.Equal("SIGNED", work.Case.Outcome);
    }

    [Fact]
    public void a_task_is_never_handed_to_a_person_the_step_has_no_action_for()
    {
        // Only a clerk signs, and the escalation would give a late task to the holder's manager.
        var signOff = Compile(SampleDocuments.SignOff
            .Replace("\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1,",
                "\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1, \"rights\": { \"allow\": { \"groups\": [\"CLERKS\"] } },", StringComparison.Ordinal)
            .Replace("\"action\": \"reassign\", \"to\": { \"groups\": [\"SUPERVISORS\"] }", "\"action\": \"reassign\", \"to\": { \"managerOf\": \"holder\" }", StringComparison.Ordinal));
        Assert.Contains("buying:CLERKS", signOff.RecipientGroups);
        var work = Start(signOff);
        var task = Assert.Single(work.Tasks);
        Assert.True(CaseEngine.Claim(At(signOff), work, task.Id, Clerk).IsSuccess);

        // A supervisor is no clerk: the holder cannot hand them the task, and neither can an administrator.
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Delegate(At(signOff), work, task.Id, Clerk, Supervisor, null).Errors));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Reassign(At(signOff), work, task.Id, Supervisor, Supervisor, "cover").Errors));
        Assert.Equal((Clerk.Id, null), (task.Assignee, task.DelegatedBy));

        // The manager is no clerk either: the entry is skipped and the holder keeps the task.
        Fire(signOff, work, 2, TimeSpan.FromDays(2));
        Assert.Equal(HistoryKind.TimerSkipped, work.History[^1].Kind);
        Assert.Equal((WorkTaskStatus.Reserved, Clerk.Id), (task.Status, task.Assignee));

        // Another clerk takes it and signs.
        Assert.True(CaseEngine.Delegate(At(signOff), work, task.Id, Clerk, Colleague, "on leave").IsSuccess);
        Assert.True(CaseEngine.Complete(At(signOff), work, task.Id, Colleague, new ManualAction("DONE", OrderedMap<DataValue>.Empty)).IsSuccess);
        Assert.Equal("SIGNED", work.Case.Outcome);
    }

    [Fact]
    public void a_vote_is_never_handed_to_another_voter()
    {
        var committee = Compile(SampleDocuments.Committee);
        var work = Start(committee);
        var task = work.Tasks.Single(task => task.Assignee == First.Id);

        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Delegate(At(committee), work, task.Id, First, Second, null).Errors));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Reassign(At(committee), work, task.Id, Supervisor, Third, "swap").Errors));

        // A person outside the committee may vote in a voter's place; the vote still counts once.
        Assert.True(CaseEngine.Delegate(At(committee), work, task.Id, First, Clerk, null).IsSuccess);
        Assert.True(CaseEngine.Complete(At(committee), work, task.Id, Clerk, new ManualAction("REJECT", OrderedMap<DataValue>.Empty)).IsSuccess);
        Vote(committee, work, Second, "REJECT");
        Assert.Equal((CaseStatus.Completed, "REJECTED"), (work.Case.Status, work.Case.Outcome));
    }
}
