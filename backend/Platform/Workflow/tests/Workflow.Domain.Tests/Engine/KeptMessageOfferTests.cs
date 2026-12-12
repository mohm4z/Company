using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A kept message is offered again as a delivery would be made: to a case whose own definition declares it and
/// accepts its payload, and whenever its condition may have come to hold (docs/WORKFLOW-PLAN.md §5.8).
/// </summary>
public sealed class KeptMessageOfferTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Clerk = Actor.Of(Guid.Parse("c1111111-1111-1111-1111-111111111111"), "buying:CLERKS");

    /// <summary>An order: prepared, then a receipt is issued by a case of its own, then the order waits to be paid.</summary>
    private const string OrderDocument = """
        {
          "schemaVersion": 1,
          "key": "buying.order",
          "owner": "buying",
          "name": { "en": "Order", "ar": "طلب" },
          "messages": [ { "name": "paid", "payload": { "amount": { "type": "number", "required": true } }, "whenNotAwaited": "keep", "keepFor": "P1D" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "PREPARE", "kind": "task", "name": { "en": "Prepare", "ar": "تجهيز" },
              "task": { "title": { "en": "Prepare", "ar": "تجهيز" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "RECEIPT", "kind": "call", "name": { "en": "Receipt", "ar": "إيصال" }, "call": { "definition": "buying.receipt" } },
            { "code": "AWAIT", "kind": "wait", "name": { "en": "Await payment", "ar": "انتظار الدفع" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "PREPARE", "trigger": "automatic", "order": 1 },
            { "code": "READY", "from": "PREPARE", "to": "RECEIPT", "trigger": "manual", "order": 1, "name": { "en": "Ready", "ar": "جاهز" } },
            { "code": "ISSUED", "from": "RECEIPT", "to": "AWAIT", "trigger": "joined", "order": 1 },
            { "code": "PAID", "from": "AWAIT", "to": "DONE", "trigger": "message", "order": 1, "message": "paid" }
          ]
        }
        """;

    /// <summary>The receipt: its own message of the same name carries the number of the receipt, not an amount.</summary>
    private const string ReceiptDocument = """
        {
          "schemaVersion": 1,
          "key": "buying.receipt",
          "owner": "buying",
          "name": { "en": "Receipt", "ar": "إيصال" },
          "messages": [ { "name": "paid", "payload": { "receipt": { "type": "string", "required": true } } } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "WAIT", "kind": "wait", "name": { "en": "Wait", "ar": "انتظار" } },
            { "code": "ISSUED", "kind": "end", "name": { "en": "Issued", "ar": "صدر" }, "outcome": "ISSUED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "WAIT", "trigger": "automatic", "order": 1 },
            { "code": "GOT", "from": "WAIT", "to": "ISSUED", "trigger": "message", "order": 1, "message": "paid" }
          ]
        }
        """;

    private static readonly PinnedDefinition Order = new(Guid.NewGuid(), 1, Compile(OrderDocument));
    private static readonly PinnedDefinition Receipt = new(Guid.NewGuid(), 1, Compile(ReceiptDocument));
    private static readonly PinnedDefinition Gate = new(Guid.NewGuid(), 1, Compile(SampleDocuments.Gate));

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty with { PublishedDefinitionKeys = ["buying.receipt"] });
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static EngineContext At(PinnedDefinition main, TimeSpan later = default) => new()
    {
        Definition = main.Compiled,
        DefinitionId = main.Id,
        DefinitionVersion = main.Version,
        Now = Now + later,
        Pinned = new Dictionary<Guid, PinnedDefinition> { [Order.Id] = Order, [Receipt.Id] = Receipt, [Gate.Id] = Gate },
        Callable = new Dictionary<string, PinnedDefinition> { ["buying.receipt"] = Receipt },
    };

    private static IncomingMessage Message(string name, params (string Key, DataValue Value)[] payload) => new(Guid.NewGuid(), name, DataValue.MapOf(payload));

    private static CaseWork Start(PinnedDefinition definition, params (string Key, DataValue Value)[] variables)
    {
        var started = CaseEngine.Start(At(definition), new StartRequest(null, "*", DataValue.MapOf(variables).AsMap() ?? OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    [Fact]
    public void A_kept_message_is_taken_only_by_a_case_whose_definition_accepts_it()
    {
        // Nobody waits for the payment yet: the order keeps it.
        var order = Start(Order);
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(Order), order, Message("paid", ("amount", 5))).Value);

        // The receipt opens and waits for a message of the same name. The payment is not its message: it has no
        // receipt number, and the receipt's definition would have refused it at the door.
        var prepare = Assert.Single(order.Tasks);
        Assert.True(CaseEngine.Complete(At(Order), order, prepare.Id, Clerk, new ManualAction("READY", OrderedMap<DataValue>.Empty)).IsSuccess);
        var receipt = Assert.Single(order.Children);
        Assert.Equal((CaseStatus.Running, "WAIT"), (receipt.Case.Status, receipt.Case.Step));
        Assert.Single(order.Messages);

        // Its own message ends it; the order then waits for the payment and finds the one it kept.
        Assert.Equal(DeliveryOutcome.Applied, CaseEngine.Deliver(At(Order), order, Message("paid", ("receipt", "R-1"))).Value);
        Assert.Equal(CaseStatus.Completed, receipt.Case.Status);
        Assert.Equal((CaseStatus.Completed, "DONE"), (order.Case.Status, order.Case.Step));
        Assert.Empty(order.Messages);
    }

    [Fact]
    public void A_kept_message_is_offered_again_when_the_variables_of_the_case_change()
    {
        var gate = Start(Gate, ("ready", false));
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(Gate), gate, Message("go", ("level", "high"))).Value);
        Assert.Equal("WAIT", gate.Case.Step);

        // No step is entered when a variable is set: the message is offered by the command that set it.
        var set = CaseEngine.SetVariables(At(Gate), gate, DataValue.MapOf(("ready", true)).AsMap()!, Requester);
        Assert.True(set.IsSuccess, string.Join("; ", set.Errors));
        Assert.Equal((CaseStatus.Completed, "DONE"), (gate.Case.Status, gate.Case.Step));
        Assert.Empty(gate.Messages);
    }

    [Fact]
    public void The_pending_pass_offers_a_kept_message_whose_time_has_come()
    {
        var gate = Start(Gate, ("openAt", "2026-12-12T09:00:00Z"));
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(Gate), gate, Message("go", ("level", "high"))).Value);

        // Too early: nobody takes it, and the pass says so, so that nothing is written.
        Assert.Equal(WorkflowErrors.Message.NotAwaited, Assert.Single(CaseEngine.OfferKept(At(Gate, TimeSpan.FromMinutes(30)), gate).Errors));
        Assert.Equal("WAIT", gate.Case.Step);
        Assert.Single(gate.Messages);

        // The hour has come, and nothing moved the case meanwhile: the pass is what offers the message.
        var offered = CaseEngine.OfferKept(At(Gate, TimeSpan.FromHours(2)), gate);
        Assert.True(offered.IsSuccess, string.Join("; ", offered.Errors));
        Assert.Equal((CaseStatus.Completed, "DONE"), (gate.Case.Status, gate.Case.Step));
        Assert.Empty(gate.Messages);
    }
}
