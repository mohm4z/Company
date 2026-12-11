using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>Jobs that fail and are tried again, a tree that is suspended and resumed, an operator's move, and incidents.</summary>
public sealed class OperationsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Clerk = Actor.Of(Guid.Parse("c1111111-1111-1111-1111-111111111111"), "buying:CLERKS");
    private static readonly Actor Operator = Actor.Of(Guid.Parse("d1111111-1111-1111-1111-111111111111"));
    private static readonly Guid Boss = Guid.Parse("c4444444-4444-4444-4444-444444444444");
    private static readonly Guid DefinitionId = Guid.NewGuid();
    private static readonly DataValue Paid = DataValue.MapOf(("paid", true));

    private static CompiledDefinition Compile(string json, bool valid = true)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
        Assert.True(report.IsValid == valid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document));
        return new CompiledDefinition(parsed.Document);
    }

    private static EngineContext At(CompiledDefinition definition, TimeSpan later = default, params ManagerLink[] managers) => new()
    {
        Definition = definition,
        DefinitionId = DefinitionId,
        DefinitionVersion = 1,
        Now = Now + later,
        Managers = managers,
    };

    private static CaseWork Start(CompiledDefinition definition)
    {
        var started = CaseEngine.Start(At(definition), new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    /// <summary>A settlement the clerk has checked: it waits for the payment job.</summary>
    private static (CaseWork Work, WorkJob Job) AtPay(CompiledDefinition settlement)
    {
        var work = Start(settlement);
        var task = Assert.Single(work.Tasks);
        Assert.True(CaseEngine.Claim(At(settlement), work, task.Id, Clerk).IsSuccess);
        var done = CaseEngine.Complete(At(settlement), work, task.Id, Clerk, new ManualAction("OK", OrderedMap<DataValue>.Empty));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal("PAY", work.Case.Step);
        return (work, Assert.Single(work.Jobs));
    }

    private static void Fire(CompiledDefinition definition, CaseWork work, TimerKind kind, TimeSpan at)
    {
        var timer = work.Timers.Single(timer => timer.Kind == kind && timer.IsPending);
        Assert.Equal(Now + at, timer.DueAt);
        Assert.True(CaseEngine.FireTimer(At(definition, at), work, timer.Id).IsSuccess);
    }

    [Fact]
    public void a_failed_attempt_is_offered_again_after_a_growing_wait()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);
        Assert.Equal((WorkJobStatus.Ready, 1, 2), (job.Status, job.Attempt, job.RetriesLeft));
        Assert.Equal(Now.AddMinutes(10), job.DeadlineAt);

        Assert.True(CaseEngine.FailJob(At(settlement), work, job.Id, "BANK_DOWN", "no answer", retry: true).IsSuccess);
        Assert.Equal((WorkJobStatus.Waiting, 2, 1), (job.Status, job.Attempt, job.RetriesLeft));
        Assert.Equal(Now.AddMinutes(1), job.NextAttemptAt);
        Assert.DoesNotContain(work.Timers, timer => timer.Kind == TimerKind.JobTimeout && timer.IsPending);

        // The wait is over: the second attempt is offered and told to the client systems.
        Fire(settlement, work, TimerKind.JobRetry, TimeSpan.FromMinutes(1));
        Assert.Equal(WorkJobStatus.Ready, job.Status);
        Assert.Equal(2, work.Facts.Count(fact => fact.Kind == FactKind.JobCreated));
        Assert.Equal(Now.AddMinutes(11), job.DeadlineAt);

        // The second wait is twice the first.
        Assert.True(CaseEngine.FailJob(At(settlement, TimeSpan.FromMinutes(2)), work, job.Id, "BANK_DOWN", null, retry: true).IsSuccess);
        Assert.Equal((WorkJobStatus.Waiting, 3, 0), (job.Status, job.Attempt, job.RetriesLeft));
        Assert.Equal(Now.AddMinutes(4), job.NextAttemptAt);

        // A failure of an attempt that is over changes nothing.
        Assert.Equal(WorkflowErrors.Job.StaleAttempt, Assert.Single(CaseEngine.FailJob(At(settlement), work, job.Id, "BANK_DOWN", null, retry: true, attempt: 1).Errors));

        Fire(settlement, work, TimerKind.JobRetry, TimeSpan.FromMinutes(4));
        Assert.True(CaseEngine.CompleteJob(At(settlement, TimeSpan.FromMinutes(5)), work, job.Id, Paid).IsSuccess);
        Assert.Equal(("PAID", CaseStatus.Completed, WorkJobStatus.Completed), (work.Case.Step, work.Case.Status, job.Status));
        Assert.DoesNotContain(work.Timers, timer => timer.IsPending);
    }

    [Fact]
    public void an_attempt_that_runs_out_of_time_counts_as_a_failure_that_may_be_tried_again()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);

        Fire(settlement, work, TimerKind.JobTimeout, TimeSpan.FromMinutes(10));

        Assert.Equal((WorkJobStatus.Waiting, 2, "Timeout"), (job.Status, job.Attempt, job.ErrorCode));
        Assert.Equal(Now.AddMinutes(11), job.NextAttemptAt);
    }

    [Fact]
    public void the_transition_of_the_error_code_wins_over_another_attempt()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);

        Assert.True(CaseEngine.FailJob(At(settlement), work, job.Id, "NO_FUNDS", null, retry: true).IsSuccess);

        Assert.Equal(("REFUSED", "REFUSED", WorkJobStatus.Failed), (work.Case.Step, work.Case.Outcome, job.Status));
    }

    [Fact]
    public void a_job_with_no_retry_left_and_no_way_out_stops_as_an_incident_an_operator_resolves()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);

        // The worker asks for no other attempt, and no transition takes this failure.
        Assert.True(CaseEngine.FailJob(At(settlement), work, job.Id, "BROKEN", "bad account").IsSuccess);
        var incident = Assert.Single(work.Incidents);
        Assert.Equal((IncidentKind.JobRetriesExhausted, job.Id, "PAY", true), (incident.Kind, incident.RefId, incident.Step, incident.IsOpen));
        Assert.Equal((WorkJobStatus.Incident, "PAY", CaseStatus.Running), (job.Status, work.Case.Step, work.Case.Status));
        Assert.Contains(work.Facts, fact => fact.Kind == FactKind.IncidentRaised && fact.Incident == incident);
        Assert.DoesNotContain(work.Timers, timer => timer.IsPending);

        // The operator had the account fixed: the job is offered again with its retries back.
        Assert.True(CaseEngine.ResolveIncident(At(settlement, TimeSpan.FromHours(1)), work, incident.Id, Operator).IsSuccess);
        Assert.Equal((WorkJobStatus.Ready, 2, 2), (job.Status, job.Attempt, job.RetriesLeft));
        Assert.Equal((IncidentStatus.Resolved, "Resolved", Operator.Id), (incident.Status, incident.Resolution, incident.ResolvedBy));
        Assert.Contains(work.Facts, fact => fact.Kind == FactKind.IncidentResolved && fact.Resolution == "Resolved");
        Assert.Equal(WorkflowErrors.Incident.NotFound, Assert.Single(CaseEngine.ResolveIncident(At(settlement), work, incident.Id, Operator).Errors));
    }

    [Fact]
    public void work_that_arrives_late_is_still_work_done_and_closes_the_incident()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);
        Assert.True(CaseEngine.FailJob(At(settlement), work, job.Id, "BROKEN", null).IsSuccess);
        var incident = Assert.Single(work.Incidents);

        Assert.True(CaseEngine.CompleteJob(At(settlement), work, job.Id, Paid).IsSuccess);

        Assert.Equal(("PAID", IncidentStatus.Resolved, "Repaired"), (work.Case.Step, incident.Status, incident.Resolution));
    }

    [Fact]
    public void a_suspended_case_keeps_its_tasks_and_the_time_left_on_its_timers()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var work = Start(settlement);
        var task = Assert.Single(work.Tasks);
        var timer = Assert.Single(work.Timers);
        Assert.Equal((TimerKind.TaskDue, Now.AddDays(1)), (timer.Kind, timer.DueAt));

        Assert.Equal("reason", Assert.Single(CaseEngine.Suspend(At(settlement), work, " ", Operator).Errors).Field);
        Assert.Equal(WorkflowErrors.Case.NotSuspended, Assert.Single(CaseEngine.Resume(At(settlement), work, null, Operator).Errors));

        // Six hours in, the case is stopped: eighteen hours are left.
        Assert.True(CaseEngine.Suspend(At(settlement, TimeSpan.FromHours(6)), work, "audit", Operator).IsSuccess);
        Assert.Equal((CaseStatus.Suspended, WorkTaskStatus.Suspended, TimerStatus.Held), (work.Case.Status, task.Status, timer.Status));
        Assert.True(work.Case.IsOpen && task.IsOpen);
        Assert.Contains(work.Facts, fact => fact.Kind == FactKind.CaseSuspended && fact.Reason == "audit");

        // Nobody works it, no timer fires, and it offers no action.
        Assert.Equal(WorkflowErrors.Case.Suspended, Assert.Single(CaseEngine.Claim(At(settlement), work, task.Id, Clerk).Errors));
        Assert.True(CaseEngine.FireTimer(At(settlement, TimeSpan.FromDays(2)), work, timer.Id).IsSuccess);
        Assert.Equal(TimerStatus.Held, timer.Status);
        Assert.Empty(CaseEngine.Offered(At(settlement), work, Clerk, onTask: true));

        // Three days later it runs again: the eighteen hours count from now, and the deadline of the task moved with them.
        var back = TimeSpan.FromDays(3);
        Assert.True(CaseEngine.Resume(At(settlement, back), work, "audit over", Operator).IsSuccess);
        Assert.Equal((CaseStatus.Running, WorkTaskStatus.Ready, TimerStatus.Pending), (work.Case.Status, task.Status, timer.Status));
        Assert.Equal(Now + back + TimeSpan.FromHours(18), timer.DueAt);
        Assert.Equal(timer.DueAt, task.DueAt);
        Assert.Contains(work.Facts, fact => fact.Kind == FactKind.CaseResumed);
        Assert.True(CaseEngine.Claim(At(settlement, back), work, task.Id, Clerk).IsSuccess);
    }

    [Fact]
    public void the_result_of_a_job_waits_while_the_case_is_suspended_and_is_applied_on_resume()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);
        Assert.True(CaseEngine.Suspend(At(settlement), work, "audit", Operator).IsSuccess);

        // The client system finished meanwhile: it is heard, and the case does not move yet.
        Assert.True(CaseEngine.CompleteJob(At(settlement), work, job.Id, Paid).IsSuccess);
        Assert.Equal(("PAY", CaseStatus.Suspended, WorkJob.ParkedCompleted), (work.Case.Step, work.Case.Status, job.Parked));
        Assert.True(job.IsOpen);
        Assert.Contains(work.History, line => line.Kind == HistoryKind.JobOutcomeDeferred);

        Assert.True(CaseEngine.Resume(At(settlement, TimeSpan.FromHours(1)), work, null, Operator).IsSuccess);

        // The resume itself moves nothing: the case goes on in a command of its own, its Continue timer.
        Assert.Equal(("PAY", CaseStatus.Running, WorkJob.ParkedCompleted), (work.Case.Step, work.Case.Status, job.Parked));
        var go = Assert.Single(work.Timers, timer => timer.Kind == TimerKind.Continue && timer.IsPending);
        Assert.True(CaseEngine.FireTimer(At(settlement, TimeSpan.FromHours(1)), work, go.Id).IsSuccess);

        Assert.Equal(TimerStatus.Fired, go.Status);
        Assert.Equal(("PAID", CaseStatus.Completed, WorkJobStatus.Completed), (work.Case.Step, work.Case.Status, job.Status));
        Assert.Null(job.Parked);
    }

    [Fact]
    public void a_suspended_case_can_still_be_cancelled()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var work = Start(settlement);
        Assert.True(CaseEngine.Suspend(At(settlement), work, "audit", Operator).IsSuccess);

        Assert.True(CaseEngine.Cancel(At(settlement), work, "withdrawn", Operator).IsSuccess);

        Assert.Equal(CaseStatus.Cancelled, work.Case.Status);
        Assert.Equal(WorkTaskStatus.Cancelled, Assert.Single(work.Tasks).Status);
        Assert.Equal(TimerStatus.Cancelled, Assert.Single(work.Timers).Status);
    }

    [Fact]
    public void an_operator_puts_a_case_at_another_step_of_its_flow()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var work = Start(settlement);
        var task = Assert.Single(work.Tasks);

        Assert.Equal("reason", Assert.Single(CaseEngine.MoveTo(At(settlement), work, "PAY", null, Operator).Errors).Field);
        Assert.Equal(WorkflowErrors.Action.NotOffered.Code, Assert.Single(CaseEngine.MoveTo(At(settlement), work, "NOWHERE", "repair", Operator).Errors).Code);

        Assert.True(CaseEngine.MoveTo(At(settlement), work, "PAY", "the clerk is away", Operator).IsSuccess);

        Assert.Equal(("PAY", "CHECK", WorkTaskStatus.Cancelled), (work.Case.Step, work.Case.PreviousStep, task.Status));
        Assert.Equal(WorkJobStatus.Ready, Assert.Single(work.Jobs).Status);
        var line = Assert.Single(work.History, line => line.Kind == HistoryKind.OperatorMoved);
        Assert.Equal(("CHECK", "PAY", "the clerk is away", Operator.Id), (line.FromStep, line.ToStep, line.CommentText, line.ActorId));
        Assert.Contains(work.Facts, fact => fact.Kind == FactKind.StepChanged && fact.Trigger == "operator" && fact.ToStep == "PAY");
    }

    [Fact]
    public void a_task_nobody_may_take_opens_an_incident_until_somebody_can()
    {
        // The validator stops such a definition for want of a fallback; the engine must not lose the task all the same.
        var orphan = Compile(SampleDocuments.Orphan, valid: false);
        var work = Start(orphan);
        var task = Assert.Single(work.Tasks);
        var incident = Assert.Single(work.Incidents);
        Assert.Equal((IncidentKind.NobodyResolved, task.Id), (incident.Kind, incident.RefId));
        Assert.Empty(task.Candidates);

        // Still nobody: the incident stays.
        Assert.Equal(WorkflowErrors.Incident.StillFailing, Assert.Single(CaseEngine.ResolveIncident(At(orphan), work, incident.Id, Operator).Errors));
        Assert.True(incident.IsOpen);

        // The directory now knows the manager of the starter.
        var known = At(orphan, TimeSpan.FromHours(1), new ManagerLink(Requester.Id, "buying", "line", Boss));
        Assert.True(CaseEngine.ResolveIncident(known, work, incident.Id, Operator).IsSuccess);
        Assert.Equal((IncidentStatus.Resolved, "Repaired"), (incident.Status, incident.Resolution));
        Assert.Equal(Boss.ToString("D"), Assert.Single(task.Candidates).Value);
    }

    [Fact]
    public void the_same_data_error_counts_on_one_incident_which_closes_when_the_step_is_left()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var (work, job) = AtPay(settlement);

        // The result is not the receipt the definition declares: nothing of the command may be kept.
        var refused = CaseEngine.CompleteJob(At(settlement), work, job.Id, DataValue.Of(5));
        var error = Assert.Single(refused.Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, error.Code);
        Assert.StartsWith("ValueInvalid: ", error.Message, StringComparison.Ordinal);

        // The store reads the case again and writes the fault down; a repeat counts on the same incident.
        var (fresh, again) = AtPay(settlement);
        Assert.True(CaseEngine.RecordFault(At(settlement), fresh, "ValueInvalid", error.Message).IsSuccess);
        Assert.True(CaseEngine.RecordFault(At(settlement, TimeSpan.FromMinutes(5)), fresh, "ValueInvalid", error.Message).IsSuccess);
        var incident = Assert.Single(fresh.Incidents);
        Assert.Equal((IncidentKind.MoveFailed, "ValueInvalid", 2), (incident.Kind, incident.Cause, incident.Occurrences));
        Assert.Equal(Now.AddMinutes(5), incident.LastSeenAt);
        Assert.Single(fresh.Facts, fact => fact.Kind == FactKind.IncidentRaised);

        Assert.True(CaseEngine.CompleteJob(At(settlement), fresh, again.Id, Paid).IsSuccess);
        Assert.Equal((IncidentStatus.Resolved, "StepLeft"), (incident.Status, incident.Resolution));
    }

    [Fact]
    public void a_timer_that_was_given_up_opens_an_incident_and_resolving_it_arms_the_timer_again()
    {
        var settlement = Compile(SampleDocuments.Settlement);
        var work = Start(settlement);
        var timer = Assert.Single(work.Timers);
        Assert.True(timer.IsLastAttempt(maxAttempts: 1));

        // The failure and its incident are one command: a failed timer is never without the incident that mends it.
        Assert.True(CaseEngine.GiveUpTimer(At(settlement), work, timer.Id, "boom").IsSuccess);
        Assert.Equal((TimerStatus.Failed, 1, "boom"), (timer.Status, timer.Attempts, timer.LastError));
        var incident = Assert.Single(work.Incidents);
        Assert.Equal((IncidentKind.TimerFailing, timer.Id, "boom"), (incident.Kind, incident.RefId, incident.Details));

        Assert.True(CaseEngine.ResolveIncident(At(settlement, TimeSpan.FromHours(1)), work, incident.Id, Operator).IsSuccess);
        Assert.Equal((TimerStatus.Pending, 0, Now.AddHours(1)), (timer.Status, timer.Attempts, timer.DueAt));
        Assert.False(incident.IsOpen);
    }
}
