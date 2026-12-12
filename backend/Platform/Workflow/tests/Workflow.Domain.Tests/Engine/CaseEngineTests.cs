using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

public sealed class CaseEngineTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Manager = Actor.Of(Guid.Parse("22222222-2222-2222-2222-222222222222"), "buying:MANAGERS", "buying:FINANCE");
    private static readonly Actor Accountant = Actor.Of(Guid.Parse("33333333-3333-3333-3333-333333333333"), "buying:FINANCE");

    private static EngineContext Context()
    {
        var parsed = DefinitionParser.Parse(SampleDocuments.Purchase);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document));
        return new EngineContext { Definition = new CompiledDefinition(parsed.Document), DefinitionId = Guid.NewGuid(), DefinitionVersion = 1, Now = Now };
    }

    private static CaseWork Start(EngineContext context, decimal amount, Actor? starter = null)
    {
        var result = CaseEngine.Start(context, new StartRequest("PO-1", "*", OrderedMap.Of(("amount", DataValue.Of(amount))), starter ?? Requester));
        Assert.True(result.IsSuccess, string.Join("; ", result.Errors));
        return result.Value;
    }

    private static ManualAction Approve(params (string Key, DataValue Value)[] inputs) => new("APPROVE", OrderedMap.Of(inputs));

    [Fact]
    public void a_small_amount_skips_the_manager()
    {
        var work = Start(Context(), 500);

        Assert.Equal("FINANCE", work.Case.Step);
        var task = Assert.Single(work.NewTasks);
        Assert.Equal(WorkTaskStatus.Ready, task.Status);
        Assert.Equal("buying:FINANCE", Assert.Single(task.Candidates).Value);
        Assert.Equal([FactKind.CaseStarted, FactKind.StepChanged, FactKind.StepChanged, FactKind.TaskCreated], work.Facts.Select(fact => fact.Kind));
        Assert.Equal([1L, 2L, 3L], work.Facts.Where(fact => fact.Kind != FactKind.TaskCreated).Select(fact => fact.Seq));
        Assert.Equal(1L, work.Facts.Single(fact => fact.Kind == FactKind.TaskCreated).Seq);
    }

    [Fact]
    public void a_big_amount_goes_through_the_whole_flow()
    {
        var context = Context();
        var work = Start(context, 5000);
        var managerTask = Assert.Single(work.Tasks);
        Assert.Equal("MANAGER", work.Case.Step);
        Assert.Equal("Approve 5000", managerTask.TitleEn);
        Assert.Equal(Now.AddDays(2), managerTask.DueAt);

        // A candidate completes a Ready task without claiming it first, because holderOnly is off.
        var approved = CaseEngine.Complete(context, work, managerTask.Id, Manager, Approve(("note", "ok"), ("secret", "s3")));
        Assert.True(approved.IsSuccess, string.Join("; ", approved.Errors));
        Assert.Equal("FINANCE", work.Case.Step);
        Assert.Contains("\"rounds\":1", work.Case.Data, StringComparison.Ordinal);
        Assert.Contains(work.History, line => line.Inputs?.Contains("\"secret\":\"***\"", StringComparison.Ordinal) == true);

        // The person who approved as manager may not approve again as finance; holderOnly asks for a claim.
        var financeTask = work.Tasks.Single(task => task.IsOpen);
        Assert.Equal(WorkflowErrors.Task.NotHolder, Assert.Single(CaseEngine.Complete(context, work, financeTask.Id, Accountant, Approve()).Errors));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Claim(context, work, financeTask.Id, Manager).Errors));
        Assert.Empty(CaseEngine.Offered(context, work, Manager, onTask: true));
        Assert.True(CaseEngine.Claim(context, work, financeTask.Id, Accountant).IsSuccess);
        Assert.True(CaseEngine.Complete(context, work, financeTask.Id, Accountant, Approve()).IsSuccess);

        // The job step asks a client system to do the work and waits for its answer.
        Assert.Equal("RECORD", work.Case.Step);
        var job = Assert.Single(work.Jobs);
        Assert.Equal("{\"amount\":5000}", job.Input);
        Assert.True(CaseEngine.CompleteJob(context, work, job.Id, DataValue.MapOf(("number", "R-9"))).IsSuccess);

        Assert.Equal(CaseStatus.Completed, work.Case.Status);
        Assert.Equal("APPROVED", work.Case.Outcome);
        Assert.Null(work.Case.OpenSlot);
        Assert.Contains("\"record\":{\"number\":\"R-9\"}", work.Case.Data, StringComparison.Ordinal);
        Assert.Equal(FactKind.CaseCompleted, work.Facts[^1].Kind);
        Assert.Equal(Enumerable.Range(1, work.History.Count).Select(seq => (long)seq), work.History.Select(line => line.Seq));
        Assert.Equal(WorkflowErrors.Job.StaleAttempt, Assert.Single(CaseEngine.CompleteJob(context, work, job.Id, DataValue.Null).Errors));
    }

    [Fact]
    public void the_rules_of_a_manual_transition_are_enforced()
    {
        var context = Context();
        var work = Start(context, 5000, Manager);
        var task = Assert.Single(work.Tasks);

        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Complete(context, work, task.Id, Requester, Approve()).Errors));
        Assert.Equal(WorkflowErrors.Action.NotPermitted, Assert.Single(CaseEngine.Complete(context, work, task.Id, Manager, Approve()).Errors));
        Assert.Equal(WorkflowErrors.Action.NotOffered, Assert.Single(CaseEngine.Complete(context, work, task.Id, Manager, new ManualAction("NOPE", OrderedMap<DataValue>.Empty)).Errors));

        var missing = CaseEngine.Complete(context, work, task.Id, Manager, new ManualAction("REJECT", OrderedMap<DataValue>.Empty));
        Assert.Equal(["comment", "reason"], missing.Errors.Select(error => error.Field));
        var wrong = CaseEngine.Complete(context, work, task.Id, Manager, new ManualAction("REJECT", OrderedMap.Of(("amount", DataValue.Of(1))), "no", "OTHER"));
        Assert.Equal(["reason", "amount"], wrong.Errors.Select(error => error.Field));
        Assert.Equal("MANAGER", work.Case.Step);

        var rejected = CaseEngine.Complete(context, work, task.Id, Manager, new ManualAction("REJECT", OrderedMap<DataValue>.Empty, "too much", "BUDGET"));
        Assert.True(rejected.IsSuccess, string.Join("; ", rejected.Errors));
        Assert.Equal("REJECTED", work.Case.Outcome);
        Assert.Equal(WorkflowErrors.Task.Closed, Assert.Single(CaseEngine.Complete(context, work, task.Id, Manager, Approve()).Errors));
    }

    [Fact]
    public void start_refuses_variables_that_do_not_fit()
    {
        var context = Context();

        var missing = CaseEngine.Start(context, new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.Equal("amount", Assert.Single(missing.Errors).Field);
        var wrong = CaseEngine.Start(context, new StartRequest(null, "*", OrderedMap.Of(("amount", DataValue.Of(-1)), ("other", DataValue.Of(1))), Requester));
        Assert.Equal(["amount", "other"], wrong.Errors.Select(error => error.Field));
    }

    [Fact]
    public void cancel_closes_the_open_work_and_a_failed_job_takes_its_transition()
    {
        var context = Context();
        var cancelled = Start(context, 500);
        Assert.True(CaseEngine.Cancel(context, cancelled, "withdrawn", Requester).IsSuccess);
        Assert.Equal(CaseStatus.Cancelled, cancelled.Case.Status);
        Assert.Equal(WorkTaskStatus.Cancelled, Assert.Single(cancelled.Tasks).Status);
        Assert.Equal(WorkflowErrors.Case.Closed, Assert.Single(CaseEngine.Cancel(context, cancelled, "again", Requester).Errors));

        var failed = Start(context, 500);
        var task = Assert.Single(failed.Tasks);
        Assert.True(CaseEngine.Claim(context, failed, task.Id, Accountant).IsSuccess);
        Assert.True(CaseEngine.Complete(context, failed, task.Id, Accountant, Approve()).IsSuccess);
        Assert.True(CaseEngine.FailJob(context, failed, Assert.Single(failed.Jobs).Id, "LEDGER_DOWN", "no answer").IsSuccess);
        Assert.Equal("REJECTED", failed.Case.Outcome);
    }

    [Fact]
    public void cancellation_checks_the_history_text_limit_before_changing_work()
    {
        var context = Context();
        var work = Start(context, 500);
        var version = work.Case.Version;
        var events = work.Facts.Count;
        var refused = CaseEngine.Cancel(context, work, new string('x', 2001), Requester);
        Assert.Equal("reason", Assert.Single(refused.Errors).Field);
        Assert.Equal(CaseStatus.Running, work.Case.Status);
        Assert.Equal(version, work.Case.Version);
        Assert.Equal(events, work.Facts.Count);
        Assert.True(CaseEngine.Cancel(context, work, new string('x', 2000), Requester).IsSuccess);
    }

    [Fact]
    public void nested_calls_reach_the_configured_depth_limit()
    {
        const string document = """
            {"schemaVersion":1,"key":"buying.loop","owner":"buying","name":{"en":"Nested","ar":"متداخل"},
             "steps":[{"code":"START","kind":"start","name":{"en":"Start","ar":"بدء"}},
                      {"code":"CALL","kind":"call","name":{"en":"Call","ar":"نداء"},"call":{"definition":"buying.loop"}}],
             "transitions":[{"code":"GO","from":"START","to":"CALL","trigger":"automatic","order":1}]}
            """;
        var parsed = DefinitionParser.Parse(document);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var pinned = new PinnedDefinition(Guid.NewGuid(), 1, new CompiledDefinition(parsed.Document));
        var context = new EngineContext
        {
            Definition = pinned.Compiled,
            DefinitionId = pinned.Id,
            DefinitionVersion = pinned.Version,
            Now = Now,
            MaxDepth = 512,
            MaxAutomaticSteps = 4096,
            Callable = new Dictionary<string, PinnedDefinition> { ["buying.loop"] = pinned },
            Pinned = new Dictionary<Guid, PinnedDefinition> { [pinned.Id] = pinned },
        };

        var started = CaseEngine.Start(context, new StartRequest("DEPTH", "*", OrderedMap<DataValue>.Empty, Requester));

        Assert.StartsWith("TreeTooDeep", Assert.Single(started.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void the_validator_refuses_a_broken_flow()
    {
        var broken = SampleDocuments.Purchase.Replace("\"to\": \"FINANCE\", \"trigger\": \"automatic\"", "\"to\": \"NOWHERE\", \"trigger\": \"automatic\"", StringComparison.Ordinal);
        var parsed = DefinitionParser.Parse(broken);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));

        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);

        Assert.False(report.IsValid);
        Assert.True(report.Has(ValidationCodes.WF007));
    }
}
