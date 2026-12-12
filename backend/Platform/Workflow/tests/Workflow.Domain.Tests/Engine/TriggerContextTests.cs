using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// What a trigger brings is read by the transition it takes: the answer of a job as <c>job.result.*</c> and
/// <c>job.errorCode</c>, the votes of a step as <c>step.votes.*</c> (docs/WORKFLOW-PLAN.md §3.4). A rule that reads
/// them anywhere else is refused when the definition is checked.
/// </summary>
public sealed class TriggerContextTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DefinitionId = Guid.NewGuid();
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor First = Actor.Of(Guid.Parse("a1111111-1111-1111-1111-111111111111"));
    private static readonly Actor Second = Actor.Of(Guid.Parse("a2222222-2222-2222-2222-222222222222"));
    private static readonly Actor Third = Actor.Of(Guid.Parse("a3333333-3333-3333-3333-333333333333"));

    /// <summary>A check by another system: what it answers decides where the case goes and is written down.</summary>
    private const string Checked = """
        {
          "schemaVersion": 1,
          "key": "buying.checked",
          "owner": "buying",
          "name": { "en": "Checked", "ar": "مفحوص" },
          "variables": { "number": { "type": "string" }, "why": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "CHECK", "kind": "job", "name": { "en": "Check", "ar": "فحص" }, "job": { "type": "buying.check" } },
            { "code": "AGREED", "kind": "end", "name": { "en": "Agreed", "ar": "موافق" }, "outcome": "APPROVED" },
            { "code": "REFUSED", "kind": "end", "name": { "en": "Refused", "ar": "مرفوض" }, "outcome": "REJECTED" },
            { "code": "BROKE", "kind": "end", "name": { "en": "No funds", "ar": "لا رصيد" }, "outcome": "NO_FUNDS" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
            { "code": "YES", "from": "CHECK", "to": "AGREED", "trigger": "jobCompleted", "order": 1,
              "condition": { "field": "job.result.approved", "op": "eq", "value": true },
              "effects": [ { "do": "setVariables", "set": { "number": { "$": "job.result.number" } } } ] },
            { "code": "NO", "from": "CHECK", "to": "REFUSED", "trigger": "jobCompleted", "order": 2 },
            { "code": "NO_FUNDS", "from": "CHECK", "to": "BROKE", "trigger": "jobFailed", "order": 3,
              "condition": { "field": "job.errorCode", "op": "eq", "value": "NO_FUNDS" },
              "effects": [ { "do": "setVariables", "set": { "why": { "$": "job.errorCode" } } } ] }
          ]
        }
        """;

    private const string Counted = """ "effects": [ { "do": "setVariables", "set": { "yes": { "$": "step.votes.APPROVE" }, "no": { "$": "step.votes.REJECT" } } } ]""";

    /// <summary>The committee of the samples, which writes down how the vote went when it is decided or split.</summary>
    private static readonly string Tallied = SampleDocuments.Committee
        .Replace("\"variables\": { \"note\": { \"type\": \"string\" } }", "\"variables\": { \"note\": { \"type\": \"string\" }, \"yes\": { \"type\": \"number\" }, \"no\": { \"type\": \"number\" } }", StringComparison.Ordinal)
        .Replace("\"to\": \"APPROVED\", \"trigger\": \"manual\", \"order\": 1,", "\"to\": \"APPROVED\", \"trigger\": \"manual\", \"order\": 1," + Counted + ",", StringComparison.Ordinal)
        .Replace("\"trigger\": \"deadlock\", \"order\": 3 }", "\"trigger\": \"deadlock\", \"order\": 3," + Counted + " }", StringComparison.Ordinal);

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document!));
        return new CompiledDefinition(parsed.Document!);
    }

    private static IReadOnlyList<string> Refused(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        return [.. DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty).Findings
            .Where(finding => finding.Code == ValidationCodes.WF011).Select(finding => finding.Message)];
    }

    private static EngineContext At(CompiledDefinition definition) => new()
    {
        Definition = definition,
        DefinitionId = DefinitionId,
        DefinitionVersion = 1,
        Now = Now,
    };

    private static CaseWork Start(CompiledDefinition definition)
    {
        var started = CaseEngine.Start(At(definition), new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static void Vote(CompiledDefinition definition, CaseWork work, Actor voter, string action)
    {
        var task = work.Tasks.Single(task => task.IsOpen && task.Assignee == voter.Id);
        var voted = CaseEngine.Complete(At(definition), work, task.Id, voter, new ManualAction(action, OrderedMap<DataValue>.Empty));
        Assert.True(voted.IsSuccess, string.Join("; ", voted.Errors));
    }

    [Fact]
    public void What_a_job_answered_chooses_the_transition_and_is_read_by_its_effects()
    {
        var definition = Compile(Checked);
        var work = Start(definition);
        var done = CaseEngine.CompleteJob(At(definition), work, Assert.Single(work.Jobs).Id, DataValue.MapOf(("approved", true), ("number", "R-9")));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal("AGREED", work.Case.Step);
        Assert.Contains("\"number\":\"R-9\"", work.Case.Data, StringComparison.Ordinal);

        // An answer that does not agree takes the next transition, as before.
        var other = Start(definition);
        Assert.True(CaseEngine.CompleteJob(At(definition), other, Assert.Single(other.Jobs).Id, DataValue.MapOf(("approved", false))).IsSuccess);
        Assert.Equal("REFUSED", other.Case.Step);
    }

    [Fact]
    public void The_code_of_a_failed_job_chooses_the_transition_and_is_read_by_its_effects()
    {
        var definition = Compile(Checked);
        var work = Start(definition);
        var failed = CaseEngine.FailJob(At(definition), work, Assert.Single(work.Jobs).Id, "NO_FUNDS", "The account is empty.");
        Assert.True(failed.IsSuccess, string.Join("; ", failed.Errors));
        Assert.Equal("BROKE", work.Case.Step);
        Assert.Contains("\"why\":\"NO_FUNDS\"", work.Case.Data, StringComparison.Ordinal);

        // Another code does not meet the condition: no transition takes the failure and the job stops as an incident.
        var other = Start(definition);
        Assert.True(CaseEngine.FailJob(At(definition), other, Assert.Single(other.Jobs).Id, "DOWN", null).IsSuccess);
        Assert.Equal("CHECK", other.Case.Step);
        Assert.Equal(IncidentKind.JobRetriesExhausted, Assert.Single(other.Incidents).Kind);
    }

    [Fact]
    public void The_votes_of_a_step_are_read_by_the_transition_that_leaves_it()
    {
        var committee = Compile(Tallied);
        var agreed = Start(committee);
        Vote(committee, agreed, First, "APPROVE");
        Vote(committee, agreed, Second, "APPROVE");
        Vote(committee, agreed, Third, "APPROVE");
        Assert.Equal("APPROVED", agreed.Case.Step);
        Assert.Contains("\"yes\":3", agreed.Case.Data, StringComparison.Ordinal);
        Assert.Contains("\"no\":0", agreed.Case.Data, StringComparison.Ordinal);

        // Two for and one against can neither approve nor reject: the deadlock transition reads the same count.
        var split = Start(committee);
        Vote(committee, split, First, "APPROVE");
        Vote(committee, split, Second, "REJECT");
        Vote(committee, split, Third, "APPROVE");
        Assert.Equal("SPLIT", split.Case.Step);
        Assert.Contains("\"yes\":2", split.Case.Data, StringComparison.Ordinal);
        Assert.Contains("\"no\":1", split.Case.Data, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_that_reads_what_its_trigger_does_not_bring_is_refused()
    {
        // The answer of a job, read by a transition no job takes.
        Assert.Contains(Refused(Tallied.Replace("step.votes.REJECT", "job.result.number", StringComparison.Ordinal)), message => message.Contains("'job.result.number'", StringComparison.Ordinal));

        // A field a job does not have.
        Assert.Contains(Refused(Checked.Replace("job.result.number", "job.number", StringComparison.Ordinal)), message => message.Contains("'job.number' is not a field of a job", StringComparison.Ordinal));

        // The votes of a step nobody votes on, and of an action the step does not have.
        Assert.Contains(Refused(Checked.Replace("job.result.number", "step.votes.YES", StringComparison.Ordinal)), message => message.Contains("'step.votes.YES'", StringComparison.Ordinal));
        Assert.Contains(Refused(Tallied.Replace("step.votes.REJECT", "step.votes.ABSTAIN", StringComparison.Ordinal)), message => message.Contains("names no action of step 'VOTE'", StringComparison.Ordinal));
    }
}
