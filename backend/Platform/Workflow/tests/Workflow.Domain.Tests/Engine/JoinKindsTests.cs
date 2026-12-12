using System.Globalization;
using System.Text;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// The joins that do not wait for every branch (docs/plans/WORKFLOW-PLAN.md §5.5): three suppliers are asked for a quote at
/// the same time, and the fork goes on after the first, after two, or at once.
/// </summary>
public sealed class JoinKindsTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Buyer = Actor.Of(Guid.Parse("55555555-5555-5555-5555-555555555555"), "buying:BUYERS");

    private static string Quotes(string join)
    {
        var steps = new StringBuilder();
        var transitions = new StringBuilder();
        foreach (var code in new[] { "A", "B", "C" })
        {
            steps.Append(CultureInfo.InvariantCulture, $$"""
                { "code": "{{code}}_QUOTE", "kind": "task", "name": { "en": "Quote {{code}}", "ar": "عرض {{code}}" },
                  "task": { "title": { "en": "Quote of {{code}}", "ar": "عرض {{code}}" }, "actors": { "groups": ["BUYERS"] } } },
                { "code": "{{code}}_END", "kind": "end", "name": { "en": "Quoted {{code}}", "ar": "تم عرض {{code}}" }, "outcome": "QUOTED" },
                """);
            transitions.Append(CultureInfo.InvariantCulture, $$"""
                { "code": "{{code}}_SEND", "from": "{{code}}_QUOTE", "to": "{{code}}_END", "trigger": "manual", "order": 1, "name": { "en": "Send", "ar": "إرسال" } },
                """);
        }

        return $$"""
            {
              "schemaVersion": 1,
              "key": "buying.quotes",
              "owner": "buying",
              "name": { "en": "Quotes", "ar": "عروض" },
              "steps": [
                { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
                { "code": "ASK", "kind": "fork", "name": { "en": "Ask", "ar": "طلب" },
                  "branches": [ { "code": "A", "start": "A_QUOTE" }, { "code": "B", "start": "B_QUOTE" }, { "code": "C", "start": "C_QUOTE" } ],
                  "join": {{join}} },
                {{steps}}
                { "code": "PICK", "kind": "task", "name": { "en": "Pick", "ar": "اختيار" },
                  "task": { "title": { "en": "Pick a quote", "ar": "اختيار عرض" }, "actors": { "groups": ["BUYERS"] } } },
                { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "PICKED" }
              ],
              "transitions": [
                { "code": "BEGIN", "from": "START", "to": "ASK", "trigger": "automatic", "order": 1 },
                { "code": "ENOUGH", "from": "ASK", "to": "PICK", "trigger": "joined", "order": 1 },
                {{transitions}}
                { "code": "CHOOSE", "from": "PICK", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Choose", "ar": "اختر" } }
              ]
            }
            """;
    }

    private sealed class Flow
    {
        private readonly PinnedDefinition _pinned;

        public Flow(string join)
        {
            var parsed = DefinitionParser.Parse(Quotes(join));
            Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
            var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty);
            Assert.True(report.IsValid, string.Join("; ", report.Findings));
            Assert.Empty(EngineSupport.Check(parsed.Document));
            _pinned = new PinnedDefinition(Guid.NewGuid(), 1, new CompiledDefinition(parsed.Document));
            var started = CaseEngine.Start(Context(), new StartRequest("Q-1", "*", OrderedMap<DataValue>.Empty, Requester));
            Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
            Root = started.Value;
        }

        public CaseWork Root { get; }

        public CaseWork Branch(string code) => Root.Children.Single(child => child.Case.BranchCode == code);

        public void Act(CaseWork work, string action)
        {
            var done = CaseEngine.Complete(Context(), work, work.Tasks.Single(task => task.IsOpen).Id, Buyer, new ManualAction(action, OrderedMap<DataValue>.Empty));
            Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        }

        private EngineContext Context() => new()
        {
            Definition = _pinned.Compiled,
            DefinitionId = _pinned.Id,
            DefinitionVersion = _pinned.Version,
            Now = Now,
            Pinned = new Dictionary<Guid, PinnedDefinition> { [_pinned.Id] = _pinned },
        };
    }

    [Fact]
    public void join_any_goes_on_with_the_first_branch_and_stops_the_others()
    {
        var flow = new Flow("\"any\"");
        Assert.Equal(("ASK", 1, 3), (flow.Root.Case.Step, flow.Root.Case.JoinExpected, flow.Root.Children.Count));

        flow.Act(flow.Branch("B"), "B_SEND");

        Assert.Equal("PICK", flow.Root.Case.Step);
        Assert.Equal((CaseStatus.Completed, "QUOTED"), (flow.Branch("B").Case.Status, flow.Branch("B").Case.Outcome));
        foreach (var other in new[] { "A", "C" })
        {
            Assert.Equal(CaseStatus.Cancelled, flow.Branch(other).Case.Status);
            Assert.Equal(WorkTaskStatus.Cancelled, flow.Branch(other).Tasks.Single().Status);
            Assert.Equal("JoinFired", flow.Branch(other).History.Single(line => line.Kind == HistoryKind.CaseCancelled).CommentText);
        }

        Assert.Single(flow.Root.History, line => line.Kind == HistoryKind.ArrivalCounted);
        flow.Act(flow.Root, "CHOOSE");
        Assert.Equal((CaseStatus.Completed, "PICKED"), (flow.Root.Case.Status, flow.Root.Case.Outcome));
    }

    [Fact]
    public void join_count_waits_for_that_many_branches_then_stops_the_rest()
    {
        var flow = new Flow("{ \"count\": 2 }");
        Assert.Equal(2, flow.Root.Case.JoinExpected);

        flow.Act(flow.Branch("A"), "A_SEND");
        Assert.Equal(("ASK", 1), (flow.Root.Case.Step, flow.Root.Case.JoinArrived));
        Assert.True(flow.Branch("B").Case.IsOpen);
        Assert.True(flow.Branch("C").Case.IsOpen);

        flow.Act(flow.Branch("C"), "C_SEND");

        Assert.Equal("PICK", flow.Root.Case.Step);
        Assert.Equal(2, flow.Root.History.Count(line => line.Kind == HistoryKind.ArrivalCounted));
        Assert.Equal(CaseStatus.Cancelled, flow.Branch("B").Case.Status);
        Assert.Equal("JoinFired", flow.Branch("B").History.Single(line => line.Kind == HistoryKind.CaseCancelled).CommentText);
        Assert.Equal(1, flow.Root.Tasks.Count(task => task.IsOpen));
    }

    [Fact]
    public void join_none_goes_on_at_once_and_its_branches_run_on_their_own_until_the_case_closes()
    {
        var flow = new Flow("\"none\"");

        // The fork did not wait: the case is past it, and the three branches are open beside it.
        Assert.Equal(("PICK", 0), (flow.Root.Case.Step, flow.Root.Case.JoinExpected));
        Assert.All(flow.Root.Children, child => Assert.True(child.Case.IsOpen && child.Case.Detached));

        // A branch that ends reports nothing to the case that forked it.
        flow.Act(flow.Branch("A"), "A_SEND");
        Assert.Equal((CaseStatus.Completed, "QUOTED"), (flow.Branch("A").Case.Status, flow.Branch("A").Case.Outcome));
        Assert.Contains(flow.Branch("A").History, line => line.Kind == HistoryKind.ArrivalDiscarded);
        Assert.DoesNotContain(flow.Root.History, line => line.Kind == HistoryKind.ArrivalCounted);
        Assert.Equal("PICK", flow.Root.Case.Step);
        Assert.True(flow.Branch("B").Case.IsOpen);

        // The branches still open end with the case.
        flow.Act(flow.Root, "CHOOSE");
        Assert.Equal((CaseStatus.Completed, "PICKED"), (flow.Root.Case.Status, flow.Root.Case.Outcome));
        foreach (var open in new[] { "B", "C" })
        {
            Assert.Equal(CaseStatus.Cancelled, flow.Branch(open).Case.Status);
            Assert.Equal("ParentClosed", flow.Branch(open).History.Single(line => line.Kind == HistoryKind.CaseCancelled).CommentText);
        }

        Assert.Equal(CaseStatus.Completed, flow.Branch("A").Case.Status);
    }
}
