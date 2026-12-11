using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A fact that meets a data error of its case is accepted and kept beside the incident, and resolving the incident
/// tries it again (docs/WORKFLOW-PLAN.md §5.2b).
/// </summary>
public sealed class ParkedFactsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DefinitionId = Guid.NewGuid();
    private static readonly Actor Operator = Actor.Of(Guid.Parse("d1111111-1111-1111-1111-111111111111"));
    private static readonly DataValue Paid = DataValue.MapOf(("paid", true));

    /// <summary>What is charged may not pass a thousand: a larger amount stops the outcome of the payment.</summary>
    private const string Gated = """
        {
          "schemaVersion": 1,
          "key": "buying.gated",
          "owner": "buying",
          "name": { "en": "Gated", "ar": "مشروط" },
          "variables": { "amount": { "type": "number", "required": true, "min": 0 }, "charged": { "type": "number", "max": 1000 },
                         "receipt": { "type": "object" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "PAY", "kind": "job", "name": { "en": "Pay", "ar": "دفع" }, "job": { "type": "buying.pay", "resultInto": "receipt" } },
            { "code": "PAID", "kind": "end", "name": { "en": "Paid", "ar": "مدفوع" }, "outcome": "PAID" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "PAY", "trigger": "automatic", "order": 1 },
            { "code": "DONE", "from": "PAY", "to": "PAID", "trigger": "jobCompleted", "order": 1,
              "effects": [ { "do": "setVariables", "set": { "charged": { "$": "vars.amount" } } } ] }
          ]
        }
        """;

    private static readonly CompiledDefinition Definition = Compile(Gated);

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static EngineContext At(TimeSpan later = default) => new()
    {
        Definition = Definition,
        DefinitionId = DefinitionId,
        DefinitionVersion = 1,
        Now = Now + later,
    };

    private static (CaseWork Work, WorkJob Job) AtPay()
    {
        var started = CaseEngine.Start(At(), new StartRequest(null, "*", OrderedMap.Of(("amount", DataValue.Of(5000))), Operator));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.Equal("PAY", started.Value.Case.Step);
        return (started.Value, Assert.Single(started.Value.Jobs));
    }

    /// <summary>What the store does after the data error: the case is read again, the fault written down, the outcome kept.</summary>
    private static (CaseWork Work, WorkJob Job, Incident Incident) Faulted()
    {
        var (spoilt, first) = AtPay();
        var error = Assert.Single(CaseEngine.CompleteJob(At(), spoilt, first.Id, Paid).Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, error.Code);
        Assert.StartsWith("ValueInvalid: ", error.Message, StringComparison.Ordinal);

        var (work, job) = AtPay();
        Assert.True(CaseEngine.RecordFault(At(), work, "ValueInvalid", error.Message).IsSuccess);
        Assert.True(CaseEngine.ParkOutcome(At(), work, job.Id, WorkJob.ParkedCompleted, Paid.ToJson(), null, null).IsSuccess);
        Assert.Equal((WorkJob.ParkedCompleted, true, "PAY", CaseStatus.Running), (job.Parked, job.IsOpen, work.Case.Step, work.Case.Status));
        return (work, job, Assert.Single(work.Incidents));
    }

    private static void Agree(CaseWork work) =>
        Assert.True(CaseEngine.SetVariables(At(TimeSpan.FromHours(1)), work, OrderedMap.Of(("amount", DataValue.Of(500))), Operator).IsSuccess);

    [Fact]
    public void resolving_the_incident_applies_the_outcome_that_waited_on_the_job()
    {
        var (work, job, incident) = Faulted();
        Assert.Equal((IncidentKind.MoveFailed, "ValueInvalid", true), (incident.Kind, incident.Cause, incident.IsOpen));

        // The operator repairs the cause, then says so: the outcome goes through as if the worker had just answered.
        Agree(work);
        Assert.Equal("PAY", work.Case.Step);
        var resolved = CaseEngine.ResolveIncident(At(TimeSpan.FromHours(1)), work, incident.Id, Operator);

        Assert.True(resolved.IsSuccess, string.Join("; ", resolved.Errors));
        Assert.Equal((CaseStatus.Completed, "PAID", WorkJobStatus.Completed, null), (work.Case.Status, work.Case.Step, job.Status, job.Parked));
        Assert.Equal(IncidentStatus.Resolved, incident.Status);
        Assert.Contains("\"receipt\":{\"paid\":true}", work.Case.Data, StringComparison.Ordinal);
    }

    [Fact]
    public void resolving_the_incident_while_the_cause_is_still_there_is_refused_with_the_cause()
    {
        var (work, _, incident) = Faulted();

        var error = Assert.Single(CaseEngine.ResolveIncident(At(TimeSpan.FromHours(1)), work, incident.Id, Operator).Errors);

        Assert.Equal(WorkflowErrors.Action.DataError.Code, error.Code);
        Assert.StartsWith("ValueInvalid: ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void a_new_answer_of_the_worker_replaces_the_outcome_that_waits()
    {
        var (work, job, incident) = Faulted();
        Agree(work);

        Assert.True(CaseEngine.CompleteJob(At(TimeSpan.FromHours(1)), work, job.Id, DataValue.MapOf(("paid", false))).IsSuccess);

        Assert.Equal((CaseStatus.Completed, WorkJobStatus.Completed, null), (work.Case.Status, job.Status, job.Parked));
        Assert.Contains("\"receipt\":{\"paid\":false}", work.Case.Data, StringComparison.Ordinal);
        Assert.Equal((IncidentStatus.Resolved, "StepLeft"), (incident.Status, incident.Resolution));
    }

    [Fact]
    public void a_failure_reported_after_an_outcome_was_kept_replaces_it_too()
    {
        var (work, job, _) = Faulted();

        Assert.True(CaseEngine.FailJob(At(TimeSpan.FromHours(1)), work, job.Id, "BANK_DOWN", "no answer").IsSuccess);

        // No transition takes the failure and no retry was asked for: the job stops as an incident of its own.
        Assert.Equal((WorkJobStatus.Incident, null), (job.Status, job.Parked));
    }

    [Fact]
    public void an_outcome_cannot_be_kept_on_a_job_that_is_over()
    {
        var (work, job, _) = Faulted();
        Agree(work);
        Assert.True(CaseEngine.CompleteJob(At(TimeSpan.FromHours(1)), work, job.Id, Paid).IsSuccess);

        Assert.Equal(WorkflowErrors.Job.StaleAttempt, Assert.Single(CaseEngine.ParkOutcome(At(), work, job.Id, WorkJob.ParkedCompleted, Paid.ToJson(), null, null).Errors));
    }
}
