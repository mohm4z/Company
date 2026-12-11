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
/// One command makes a bounded number of moves without waiting, counted over the whole tree: automatic and joined
/// transitions and every child entered (docs/WORKFLOW-PLAN.md §5.2). A definition that loops ends as a data error
/// instead of running until the process ends.
/// </summary>
public sealed class MoveBudgetTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>A fork that waits for no branch and whose joined transition comes back to it: it never waits.</summary>
    private const string ForkThatJoinsBackAtOnce = """
        {
          "schemaVersion": 1,
          "key": "buying.spin",
          "owner": "buying",
          "name": { "en": "Spin", "ar": "دوران" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "SPIN", "kind": "fork", "name": { "en": "Spin", "ar": "دوران" },
              "branches": [ { "code": "A", "start": "A_END" } ], "join": "none" },
            { "code": "A_END", "kind": "end", "name": { "en": "End of A", "ar": "نهاية" }, "outcome": "DONE" },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "SPIN", "trigger": "automatic", "order": 1 },
            { "code": "AGAIN", "from": "SPIN", "to": "SPIN", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    /// <summary>A fork whose every branch ends at once, joined to an automatic step that leads back to the fork.</summary>
    private const string BranchesThatEndAtOnce = """
        {
          "schemaVersion": 1,
          "key": "buying.loop",
          "owner": "buying",
          "name": { "en": "Loop", "ar": "حلقة" },
          "variables": { "again": { "type": "boolean" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "SPLIT", "kind": "fork", "name": { "en": "Split", "ar": "تفريع" },
              "branches": [ { "code": "A", "start": "A_END" }, { "code": "B", "start": "B_END" } ], "join": "all" },
            { "code": "A_END", "kind": "end", "name": { "en": "End of A", "ar": "نهاية أ" }, "outcome": "DONE" },
            { "code": "B_END", "kind": "end", "name": { "en": "End of B", "ar": "نهاية ب" }, "outcome": "DONE" },
            { "code": "CHECK", "kind": "route", "name": { "en": "Check", "ar": "فحص" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "SPLIT", "trigger": "automatic", "order": 1 },
            { "code": "JOINED", "from": "SPLIT", "to": "CHECK", "trigger": "joined", "order": 1 },
            { "code": "AGAIN", "from": "CHECK", "to": "SPLIT", "trigger": "automatic", "order": 1,
              "condition": { "field": "vars.again", "op": "eq", "value": true } },
            { "code": "FINISH", "from": "CHECK", "to": "DONE", "trigger": "automatic", "order": 2 }
          ]
        }
        """;

    [Fact]
    public void A_fork_that_joins_back_to_itself_at_once_ends_as_a_data_error()
    {
        var started = Start(ForkThatJoinsBackAtOnce, OrderedMap<DataValue>.Empty, budget: 64);

        var refusal = Assert.Single(started.Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, refusal.Code);
        Assert.StartsWith("AutoCapReached: ", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cycle_through_a_fork_that_waits_for_no_branch_is_refused_before_it_is_published()
    {
        var spin = DefinitionParser.Parse(ForkThatJoinsBackAtOnce);
        var loop = DefinitionParser.Parse(BranchesThatEndAtOnce);

        Assert.Contains(DefinitionValidator.Validate(spin.Document!, ValidationCatalog.Empty).Findings, finding => finding.Code == ValidationCodes.WF006);
        // A loop behind a condition is the author's to write: the budget of the command is what stops it.
        Assert.DoesNotContain(DefinitionValidator.Validate(loop.Document!, ValidationCatalog.Empty).Findings, finding => finding.Code == ValidationCodes.WF006);
    }

    [Fact]
    public void A_loop_through_a_fork_whose_branches_end_at_once_ends_as_a_data_error()
    {
        var started = Start(BranchesThatEndAtOnce, OrderedMap<DataValue>.Empty.Set("again", DataValue.Of(true)), budget: 64);

        var refusal = Assert.Single(started.Errors);
        Assert.StartsWith("AutoCapReached: ", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_budget_counts_the_moves_of_the_whole_tree_and_the_children_entered()
    {
        // One pass: BEGIN, two children entered, JOINED, FINISH. Five moves without waiting.
        var enough = Start(BranchesThatEndAtOnce, OrderedMap<DataValue>.Empty, budget: 5);
        Assert.True(enough.IsSuccess, string.Join("; ", enough.Errors));
        Assert.Equal((CaseStatus.Completed, "DONE"), (enough.Value.Case.Status, enough.Value.Case.Step));

        var short_ = Start(BranchesThatEndAtOnce, OrderedMap<DataValue>.Empty, budget: 4);
        Assert.StartsWith("AutoCapReached: ", Assert.Single(short_.Errors).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_chain_of_automatic_steps_is_cut_at_the_budget()
    {
        Assert.True(Start(Chain(8), OrderedMap<DataValue>.Empty, budget: 8).IsSuccess);
        Assert.StartsWith("AutoCapReached: ", Assert.Single(Start(Chain(9), OrderedMap<DataValue>.Empty, budget: 8).Errors).Message, StringComparison.Ordinal);
    }

    /// <summary>A start, then <paramref name="moves"/> automatic transitions in a row, the last one to the end.</summary>
    private static string Chain(int moves)
    {
        var steps = new StringBuilder();
        var transitions = new StringBuilder();
        for (var i = 1; i < moves; i++)
        {
            steps.Append(CultureInfo.InvariantCulture, $$"""{ "code": "R{{i}}", "kind": "route", "name": { "en": "R{{i}}", "ar": "م{{i}}" } },""");
        }

        for (var i = 0; i < moves; i++)
        {
            var from = i == 0 ? "START" : $"R{i}";
            var to = i == moves - 1 ? "DONE" : $"R{i + 1}";
            transitions.Append(CultureInfo.InvariantCulture, $$"""{ "code": "T{{i}}", "from": "{{from}}", "to": "{{to}}", "trigger": "automatic", "order": 1 },""");
        }

        return $$"""
            {
              "schemaVersion": 1,
              "key": "buying.chain",
              "owner": "buying",
              "name": { "en": "Chain", "ar": "سلسلة" },
              "steps": [
                { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
                {{steps}}
                { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
              ],
              "transitions": [ {{transitions.ToString().TrimEnd(',')}} ]
            }
            """;
    }

    private static BB.Domain.Result<CaseWork> Start(string document, OrderedMap<DataValue> variables, int budget)
    {
        var parsed = DefinitionParser.Parse(document);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var pinned = new PinnedDefinition(Guid.NewGuid(), 1, new CompiledDefinition(parsed.Document));
        var context = new EngineContext
        {
            Definition = pinned.Compiled,
            DefinitionId = pinned.Id,
            DefinitionVersion = pinned.Version,
            Now = Now,
            MaxAutomaticSteps = budget,
            Pinned = new Dictionary<Guid, PinnedDefinition> { [pinned.Id] = pinned },
        };
        return CaseEngine.Start(context, new StartRequest("K-1", "*", variables, null));
    }
}
