using BB.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

public sealed class TimersAndMessagesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Packer = Actor.Of(Guid.Parse("44444444-4444-4444-4444-444444444444"), "shipping:PACKERS");
    private static readonly CompiledDefinition Definition = Compile();
    private static readonly Guid DefinitionId = Guid.NewGuid();

    private static CompiledDefinition Compile()
    {
        var parsed = DefinitionParser.Parse(SampleDocuments.Delivery);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document));
        return new CompiledDefinition(parsed.Document);
    }

    private static EngineContext At(TimeSpan later = default) =>
        new() { Definition = Definition, DefinitionId = DefinitionId, DefinitionVersion = 1, Now = Now + later };

    private static StartRequest Order(params KeptMessage[] kept) =>
        new("ORD-1", "*", OrderedMap.Of(("address", DataValue.Of("Riyadh"))), null) { Kept = kept };

    private static CaseWork Start(params KeptMessage[] kept)
    {
        var started = CaseEngine.Start(At(), Order(kept));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.Equal("PACK", started.Value.Case.Step);
        return started.Value;
    }

    private static void Pack(CaseWork work, TimeSpan later = default)
    {
        var packed = CaseEngine.Complete(At(later), work, work.Tasks.Single(task => task.IsOpen).Id, Packer, new ManualAction("PACKED", OrderedMap<DataValue>.Empty));
        Assert.True(packed.IsSuccess, string.Join("; ", packed.Errors));
    }

    private static IncomingMessage Collected(string tracking = "T-1") =>
        new(Guid.NewGuid(), "parcel-collected", DataValue.MapOf(("tracking", tracking)));

    private static string? Text(CaseWork work, string variable) =>
        DataValue.Parse(work.Case.Data).AsMap() is { } map && map.TryGetValue(variable, out var value) && value is DataText text ? text.Value : null;

    [Fact]
    public void a_timer_transition_fires_when_it_is_due_and_not_before()
    {
        var work = Start();
        Pack(work);
        Assert.Equal("TRANSIT", work.Case.Step);
        var timer = Assert.Single(work.Timers, timer => timer.IsPending);
        Assert.Equal((TimerKind.Transition, "TIMEOUT", Now.AddDays(3)), (timer.Kind, timer.Ref, timer.DueAt));

        Assert.True(CaseEngine.FireTimer(At(TimeSpan.FromDays(2)), work, timer.Id).IsSuccess);
        Assert.Equal("TRANSIT", work.Case.Step);
        Assert.True(timer.IsPending);

        Assert.True(CaseEngine.FireTimer(At(TimeSpan.FromDays(3)), work, timer.Id).IsSuccess);
        Assert.Equal(TimerStatus.Fired, timer.Status);
        Assert.Equal((CaseStatus.Completed, "LOST"), (work.Case.Status, work.Case.Outcome));
        Assert.Equal("timer", work.History.Last(line => line.Kind == HistoryKind.StepChanged).TriggerKind);
    }

    [Fact]
    public void a_task_past_its_due_time_is_marked_overdue_once()
    {
        var work = Start();
        var timer = Assert.Single(work.Timers);
        Assert.Equal((TimerKind.TaskDue, Now.AddHours(4)), (timer.Kind, timer.DueAt));

        Assert.True(CaseEngine.FireTimer(At(TimeSpan.FromHours(5)), work, timer.Id).IsSuccess);
        Assert.True(CaseEngine.FireTimer(At(TimeSpan.FromHours(6)), work, timer.Id).IsSuccess);

        Assert.Equal(TimerStatus.Fired, timer.Status);
        Assert.Single(work.History, line => line.Kind == HistoryKind.TaskOverdue);
        Assert.Equal(work.Tasks[0].Id, Assert.Single(work.Facts, fact => fact.Kind == FactKind.TaskOverdue).Task?.Id);
        Assert.Equal("PACK", work.Case.Step);
    }

    [Fact]
    public void a_timer_of_a_step_the_case_left_never_fires()
    {
        var work = Start();
        var due = Assert.Single(work.Timers);
        Pack(work);
        Assert.Equal(TimerStatus.Cancelled, due.Status);

        var history = work.History.Count;
        Assert.True(CaseEngine.FireTimer(At(TimeSpan.FromDays(1)), work, due.Id).IsSuccess);
        Assert.Equal(history, work.History.Count);

        // A message ends the wait: its timer is cancelled with the step.
        var timeout = work.Timers.Single(timer => timer.IsPending);
        Assert.Equal(DeliveryOutcome.Applied, CaseEngine.Deliver(At(), work, Collected()).Value);
        Assert.Equal(TimerStatus.Cancelled, timeout.Status);
    }

    [Fact]
    public void a_message_moves_the_waiting_case_and_its_payload_is_read()
    {
        var work = Start();
        Pack(work);

        var delivered = CaseEngine.Deliver(At(TimeSpan.FromHours(1)), work, Collected("T-77"));

        Assert.Equal(DeliveryOutcome.Applied, delivered.Value);
        Assert.Equal((CaseStatus.Completed, "DELIVERED"), (work.Case.Status, work.Case.Outcome));
        Assert.Equal("T-77", Text(work, "tracking"));
        Assert.Contains(work.History, line => line.Kind == HistoryKind.MessageApplied && line.Transition == "COLLECTED");
        Assert.Equal(WorkflowErrors.Case.Closed, Assert.Single(CaseEngine.Deliver(At(), work, Collected()).Errors));
    }

    [Fact]
    public void a_message_that_comes_early_is_kept_and_taken_when_its_step_is_entered()
    {
        var work = Start();

        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(), work, Collected("T-5")).Value);
        Assert.Equal("PACK", work.Case.Step);
        Assert.Equal(Now.AddDays(1), Assert.Single(work.NewMessages).ExpiresAt);
        Assert.Contains(work.History, line => line.Kind == HistoryKind.MessageKept);

        Pack(work, TimeSpan.FromHours(2));

        Assert.Equal((CaseStatus.Completed, "DELIVERED"), (work.Case.Status, work.Case.Outcome));
        Assert.Equal("T-5", Text(work, "tracking"));
        Assert.Empty(work.Messages);
    }

    [Fact]
    public void a_kept_message_that_expired_is_dropped()
    {
        var work = Start();
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(), work, Collected()).Value);

        Pack(work, TimeSpan.FromDays(2));

        Assert.Equal("TRANSIT", work.Case.Step);
        Assert.Empty(work.Messages);
    }

    [Fact]
    public void a_message_nobody_waits_for_is_refused_and_a_wrong_one_is_named()
    {
        var work = Start();
        var version = work.Case.Version;

        Error Refusal(string name, DataValue payload) => Assert.Single(CaseEngine.Deliver(At(), work, new IncomingMessage(Guid.NewGuid(), name, payload)).Errors);

        Assert.Equal(WorkflowErrors.Message.NotAwaited, Refusal("order-cancelled", DataValue.MapOf()));
        Assert.Equal(WorkflowErrors.Message.Unknown, Refusal("order-shipped", DataValue.MapOf()));
        Assert.Equal((WorkflowErrors.Message.PayloadInvalid.Code, "tracking"), (Refusal("parcel-collected", DataValue.MapOf()) is var error ? (error.Code, error.Field) : default));
        Assert.Equal(WorkflowErrors.Message.PayloadInvalid.Code, Refusal("parcel-collected", DataValue.MapOf(("tracking", 5))).Code);
        Assert.Equal(version, work.Case.Version);
        Assert.Empty(work.Messages);
    }

    [Fact]
    public void a_message_can_open_a_case_from_its_payload()
    {
        var placed = new IncomingMessage(Guid.NewGuid(), "order-placed", DataValue.MapOf(("address", "Jeddah")));
        var request = new StartRequest("ORD-9", "*", OrderedMap<DataValue>.Empty, null);

        var started = CaseEngine.StartByMessage(At(), placed, request);

        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.Equal(("PACK", "ORD-9", "Jeddah"), (started.Value.Case.Step, started.Value.Case.BusinessKey, Text(started.Value, "address")));
        Assert.Equal(WorkflowErrors.Message.NotAwaited, Assert.Single(CaseEngine.StartByMessage(At(), Collected(), request).Errors));
    }

    [Fact]
    public void messages_kept_for_the_business_key_come_under_the_new_case()
    {
        var early = KeptMessage.ForKey(Guid.NewGuid(), "parcel-collected", "shipping.delivery", "*", "ORD-1", "{\"tracking\":\"T-0\"}", Now.AddHours(-1), TimeSpan.FromDays(1));

        var work = Start(early);
        Assert.Equal(work.Case.Id, early.CaseId);
        Assert.Empty(work.NewMessages);
        Pack(work);

        Assert.Equal((CaseStatus.Completed, "T-0"), (work.Case.Status, Text(work, "tracking")));
        Assert.Same(early, Assert.Single(work.RemovedMessages));

        // The same through a later pass: the case is open already when the message is found.
        var late = KeptMessage.ForKey(Guid.NewGuid(), "parcel-collected", "shipping.delivery", "*", "ORD-1", "{\"tracking\":\"T-2\"}", Now, TimeSpan.FromDays(1));
        var second = Start();
        Pack(second);
        Assert.True(CaseEngine.Adopt(At(), second, [late]).IsSuccess);
        Assert.Equal((CaseStatus.Completed, "T-2"), (second.Case.Status, Text(second, "tracking")));
    }
}
