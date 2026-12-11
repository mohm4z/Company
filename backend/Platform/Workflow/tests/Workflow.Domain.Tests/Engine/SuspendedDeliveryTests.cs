using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A message accepted while its tree is suspended reaches every case that waited for it, however long the tree stays
/// suspended (docs/WORKFLOW-PLAN.md §5.8), and each case goes on in a command of its own (§5.2a).
/// </summary>
public sealed class SuspendedDeliveryTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Operator = Actor.Of(Guid.Parse("d1111111-1111-1111-1111-111111111111"));

    /// <summary>Two branches, each waiting for the same message.</summary>
    internal const string Pair = """
        {
          "schemaVersion": 1,
          "key": "buying.pair",
          "owner": "buying",
          "name": { "en": "Pair", "ar": "زوج" },
          "messages": [ { "name": "go", "payload": { "level": { "type": "string" } }, "whenNotAwaited": "keep", "keepFor": "P1D" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "BOTH", "kind": "fork", "name": { "en": "Both", "ar": "كلاهما" },
              "branches": [ { "code": "A", "start": "A_WAIT" }, { "code": "B", "start": "B_WAIT" } ], "join": "all" },
            { "code": "A_WAIT", "kind": "wait", "name": { "en": "A waits", "ar": "أ ينتظر" } },
            { "code": "A_END", "kind": "end", "name": { "en": "A ends", "ar": "نهاية أ" }, "outcome": "DONE" },
            { "code": "B_WAIT", "kind": "wait", "name": { "en": "B waits", "ar": "ب ينتظر" } },
            { "code": "B_END", "kind": "end", "name": { "en": "B ends", "ar": "نهاية ب" }, "outcome": "DONE" },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "BOTH", "trigger": "automatic", "order": 1 },
            { "code": "A_GO", "from": "A_WAIT", "to": "A_END", "trigger": "message", "order": 1, "message": "go" },
            { "code": "B_GO", "from": "B_WAIT", "to": "B_END", "trigger": "message", "order": 1, "message": "go" },
            { "code": "JOINED", "from": "BOTH", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    private static readonly PinnedDefinition Pinned = new(Guid.NewGuid(), 1, Compile(Pair));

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
        Definition = Pinned.Compiled,
        DefinitionId = Pinned.Id,
        DefinitionVersion = Pinned.Version,
        Now = Now + later,
        Pinned = new Dictionary<Guid, PinnedDefinition> { [Pinned.Id] = Pinned },
    };

    private static CaseWork Start()
    {
        var started = CaseEngine.Start(At(), new StartRequest("PR-1", "*", OrderedMap<DataValue>.Empty, Operator));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.Equal(["A_WAIT", "B_WAIT"], started.Value.Children.Select(child => child.Case.Step));
        return started.Value;
    }

    private static IncomingMessage Go() => new(Guid.NewGuid(), "go", new DataMap(OrderedMap<DataValue>.Empty.Set("level", DataValue.Of("high"))));

    /// <summary>What the service does after a resume: each case of the tree goes on in a command of its own, the root first.</summary>
    private static void Continue(CaseWork root, TimeSpan at)
    {
        foreach (var member in root.Tree().ToList())
        {
            foreach (var timer in member.Timers.Where(timer => timer.Kind == TimerKind.Continue && timer.IsPending).ToList())
            {
                var fired = CaseEngine.FireTimer(At(at), member, timer.Id);
                Assert.True(fired.IsSuccess, string.Join("; ", fired.Errors));
            }
        }
    }

    [Fact]
    public void a_running_tree_gives_the_message_to_every_case_that_waits_for_it()
    {
        var root = Start();

        Assert.Equal(DeliveryOutcome.Applied, CaseEngine.Deliver(At(), root, Go()).Value);

        Assert.All(root.Children, child => Assert.Equal(CaseStatus.Completed, child.Case.Status));
        Assert.Equal((CaseStatus.Completed, "DONE"), (root.Case.Status, root.Case.Step));
    }

    [Fact]
    public void a_suspended_tree_parks_the_message_for_every_case_that_waits_and_none_is_lost_however_long_it_waits()
    {
        var root = Start();
        Assert.True(CaseEngine.Suspend(At(), root, "audit", Operator).IsSuccess);

        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(TimeSpan.FromHours(1)), root, Go()).Value);

        // One row for each waiting case, on that case, and without an end: the tree's own keep time (a day) does not apply.
        Assert.Empty(root.Messages);
        Assert.All(root.Children, child =>
        {
            var parked = Assert.Single(child.Messages);
            Assert.Equal((child.Case.Id, (DateTime?)null), (parked.ParkedFor, parked.ExpiresAt));
            Assert.Contains(child.History, line => line.Kind == HistoryKind.MessageKept);
        });

        // A month later the tree runs again. The resume itself moves no case: each one has its Continue timer.
        var back = TimeSpan.FromDays(30);
        Assert.True(CaseEngine.Resume(At(back), root, "audit over", Operator).IsSuccess);
        Assert.Equal(["A_WAIT", "B_WAIT"], root.Children.Select(child => child.Case.Step));
        Assert.All(root.Tree(), member => Assert.Single(member.Timers, timer => timer.Kind == TimerKind.Continue && timer.IsPending));

        Continue(root, back);

        Assert.All(root.Children, child =>
        {
            Assert.Equal(CaseStatus.Completed, child.Case.Status);
            Assert.Empty(child.Messages);
        });
        Assert.Equal((CaseStatus.Completed, "DONE"), (root.Case.Status, root.Case.Step));
    }

    [Fact]
    public void a_message_that_met_a_data_error_is_parked_for_every_running_case_that_waits_and_each_takes_it_by_itself()
    {
        var root = Start();
        var message = Go();

        Assert.True(CaseEngine.ParkDelivery(At(), root, message).IsSuccess);

        Assert.Empty(root.Messages);
        Assert.DoesNotContain(root.Timers, timer => timer.Kind == TimerKind.Continue);
        Assert.All(root.Children, child =>
        {
            Assert.Equal((child.Case.Id, message.MessageId), (Assert.Single(child.Messages).ParkedFor, Assert.Single(child.Messages).MessageId));
            Assert.Single(child.Timers, timer => timer.Kind == TimerKind.Continue && timer.IsPending && timer.DueAt == Now);
        });

        // Parked twice, it is still one row for each case.
        Assert.True(CaseEngine.ParkDelivery(At(), root, message).IsSuccess);
        Assert.All(root.Children, child => Assert.Single(child.Messages));

        Continue(root, TimeSpan.FromMinutes(1));
        Assert.Equal((CaseStatus.Completed, "DONE"), (root.Case.Status, root.Case.Step));
    }

    [Fact]
    public void a_message_no_case_waits_for_cannot_be_parked()
    {
        var root = Start();
        Assert.Equal(DeliveryOutcome.Applied, CaseEngine.Deliver(At(), root, Go()).Value);

        var fresh = Start();
        var other = new IncomingMessage(Guid.NewGuid(), "stop", new DataMap(OrderedMap<DataValue>.Empty));
        Assert.Equal(WorkflowErrors.Message.NotAwaited, Assert.Single(CaseEngine.ParkDelivery(At(), fresh, other).Errors));
        Assert.Empty(fresh.Tree().SelectMany(member => member.Messages));
    }

    [Fact]
    public void a_parked_message_its_case_no_longer_waits_for_is_kept_for_the_tree_once()
    {
        var root = Start();
        var a = root.Children[0];
        Assert.True(CaseEngine.Suspend(At(), root, "audit", Operator).IsSuccess);
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(), root, Go()).Value);

        // An operator closes branch A's wait while the tree is still held: its parked row has no taker any more.
        var parkedForA = Assert.Single(a.Messages);
        Assert.True(CaseEngine.Resume(At(TimeSpan.FromDays(3)), root, null, Operator).IsSuccess);
        Assert.True(CaseEngine.MoveTo(At(TimeSpan.FromDays(3)), a, "A_END", "closed by hand", Operator).IsSuccess);

        Continue(root, TimeSpan.FromDays(3));

        // B took its own row. A is closed and keeps nothing; nothing of the message is left in the tree.
        Assert.Equal(CaseStatus.Completed, root.Children[1].Case.Status);
        Assert.DoesNotContain(root.Tree().SelectMany(member => member.Messages), row => row.MessageId == parkedForA.MessageId);
    }
}
