using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// Variables set on a case reach its open branches, which read the copy the fork gave them, and stop at the cases it
/// called, which have variables of their own (docs/WORKFLOW-PLAN.md §5.2a, SetVariables).
/// </summary>
public sealed class VariableReachTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Clerk = Actor.Of(Guid.Parse("c1111111-1111-1111-1111-111111111111"), "buying:CLERKS");
    private static readonly Actor Accountant = Actor.Of(Guid.Parse("f1111111-1111-1111-1111-111111111111"), "buying:FINANCE");
    private static readonly Actor Lawyer = Actor.Of(Guid.Parse("e1111111-1111-1111-1111-111111111111"), "buying:LEGAL");

    /// <summary>Two branches: one waits until the purchase is approved, the other checks the vendor meanwhile.</summary>
    private const string HoldDocument = """
        {
          "schemaVersion": 1,
          "key": "buying.hold",
          "owner": "buying",
          "name": { "en": "Hold", "ar": "تعليق" },
          "variables": { "approved": { "type": "boolean" }, "vendor": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "SPLIT", "kind": "fork", "name": { "en": "Split", "ar": "تفريع" },
              "branches": [ { "code": "A", "start": "A_WAIT" }, { "code": "B", "start": "B_CHECK" } ], "join": "all" },
            { "code": "A_WAIT", "kind": "wait", "name": { "en": "Wait for approval", "ar": "انتظار الاعتماد" } },
            { "code": "A_END", "kind": "end", "name": { "en": "Approved", "ar": "معتمد" }, "outcome": "DONE" },
            { "code": "B_CHECK", "kind": "task", "name": { "en": "Check", "ar": "فحص" },
              "task": { "title": { "en": "Check {vars.vendor}", "ar": "فحص {vars.vendor}" }, "actors": { "groups": ["CLERKS"] } } },
            { "code": "B_END", "kind": "end", "name": { "en": "Checked", "ar": "تم الفحص" }, "outcome": "DONE" },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "SPLIT", "trigger": "automatic", "order": 1 },
            { "code": "A_GO", "from": "A_WAIT", "to": "A_END", "trigger": "automatic", "order": 1,
              "condition": { "field": "vars.approved", "op": "eq", "value": true } },
            { "code": "B_OK", "from": "B_CHECK", "to": "B_END", "trigger": "manual", "order": 1, "name": { "en": "Checked", "ar": "تم الفحص" } },
            { "code": "JOINED", "from": "SPLIT", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    private static readonly PinnedDefinition Hold = new(Guid.NewGuid(), 1, Compile(HoldDocument));
    private static readonly PinnedDefinition Review = new(Guid.NewGuid(), 1, Compile(SampleDocuments.Review));
    private static readonly PinnedDefinition Vendor = new(Guid.NewGuid(), 1, Compile(SampleDocuments.VendorCheck));

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty with { PublishedDefinitionKeys = ["buying.vendor-check"] });
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static EngineContext For(CaseWork target) => At(new[] { Hold, Review, Vendor }.Single(pinned => pinned.Id == target.Case.DefinitionId));

    private static EngineContext At(PinnedDefinition main) => new()
    {
        Definition = main.Compiled,
        DefinitionId = main.Id,
        DefinitionVersion = main.Version,
        Now = Now,
        Pinned = new Dictionary<Guid, PinnedDefinition> { [Hold.Id] = Hold, [Review.Id] = Review, [Vendor.Id] = Vendor },
        Callable = new Dictionary<string, PinnedDefinition> { ["buying.vendor-check"] = Vendor },
    };

    private static CaseWork Start(PinnedDefinition definition, params (string Key, DataValue Value)[] variables)
    {
        var started = CaseEngine.Start(At(definition), new StartRequest(null, "*", DataValue.MapOf(variables).AsMap()!, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static void Do(CaseWork member, Actor actor, string action)
    {
        var done = CaseEngine.Complete(For(member), member, Assert.Single(member.Tasks, task => task.IsOpen).Id, actor, new ManualAction(action, OrderedMap<DataValue>.Empty));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
    }

    [Fact]
    public void Variables_set_on_a_case_reach_its_open_branches()
    {
        var root = Start(Hold, ("approved", false), ("vendor", "ACME"));
        var waiting = root.Children.Single(child => child.Case.BranchCode == "A");
        var checking = root.Children.Single(child => child.Case.BranchCode == "B");
        Assert.Equal("A_WAIT", waiting.Case.Step);
        Assert.Equal("Check ACME", Assert.Single(checking.Tasks).TitleEn);

        var set = CaseEngine.SetVariables(At(Hold), root, DataValue.MapOf(("approved", true), ("vendor", "NEW")).AsMap()!, Requester);
        Assert.True(set.IsSuccess, string.Join("; ", set.Errors));

        // The branch that waited on the variable sees the new value and goes on; the other shows it in its title.
        Assert.Contains("\"approved\":true", root.Case.Data, StringComparison.Ordinal);
        Assert.Equal((CaseStatus.Completed, "A_END"), (waiting.Case.Status, waiting.Case.Step));
        Assert.Contains("\"vendor\":\"NEW\"", checking.Case.Data, StringComparison.Ordinal);
        Assert.Equal("Check NEW", Assert.Single(checking.Tasks).TitleEn);

        // The join no longer waits for a branch that could never move.
        Do(checking, Clerk, "B_OK");
        Assert.Equal((CaseStatus.Completed, "DONE"), (root.Case.Status, root.Case.Step));
    }

    [Fact]
    public void Variables_set_on_a_case_do_not_reach_a_case_it_called()
    {
        var root = Start(Review, ("vendor", "ACME"));
        Do(root.Children.Single(child => child.Case.BranchCode == "FINANCE"), Accountant, "FIN_APPROVE");
        Do(root.Children.Single(child => child.Case.BranchCode == "LEGAL"), Lawyer, "LEGAL_APPROVE");
        Assert.Equal("VENDOR", root.Case.Step);
        var called = root.Children.Single(child => child.Case.IsOpen);
        Assert.Null(called.Case.BranchCode);
        Assert.Equal("Check ACME", Assert.Single(called.Tasks).TitleEn);

        var set = CaseEngine.SetVariables(At(Review), root, DataValue.MapOf(("vendor", "NEW")).AsMap()!, Requester);
        Assert.True(set.IsSuccess, string.Join("; ", set.Errors));

        Assert.Contains("\"vendor\":\"NEW\"", root.Case.Data, StringComparison.Ordinal);
        Assert.Contains("\"vendor\":\"ACME\"", called.Case.Data, StringComparison.Ordinal);
        Assert.Equal("Check ACME", Assert.Single(called.Tasks).TitleEn);
    }
}
