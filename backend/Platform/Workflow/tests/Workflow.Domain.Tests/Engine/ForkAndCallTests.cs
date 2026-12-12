using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

public sealed class ForkAndCallTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor Reviewer = Actor.Of(Guid.Parse("55555555-5555-5555-5555-555555555555"), "buying:FINANCE", "buying:LEGAL", "buying:BUYERS");
    private static readonly PinnedDefinition Review = new(Guid.NewGuid(), 1, Compile(SampleDocuments.Review));
    private static readonly PinnedDefinition Vendor = new(Guid.NewGuid(), 3, Compile(SampleDocuments.VendorCheck));

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document, ValidationCatalog.Empty with { PublishedDefinitionKeys = ["buying.vendor-check"] });
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        Assert.Empty(EngineSupport.Check(parsed.Document));
        return new CompiledDefinition(parsed.Document);
    }

    /// <summary>The context of a command on one case of the tree: its own definition first, the others beside it.</summary>
    private static EngineContext For(CaseWork? target = null, TimeSpan later = default)
    {
        var main = target is null || target.Case.DefinitionId == Review.Id ? Review : Vendor;
        return new EngineContext
        {
            Definition = main.Compiled,
            DefinitionId = main.Id,
            DefinitionVersion = main.Version,
            Now = Now + later,
            Pinned = new Dictionary<Guid, PinnedDefinition> { [Review.Id] = Review, [Vendor.Id] = Vendor },
            Callable = new Dictionary<string, PinnedDefinition> { ["buying.vendor-check"] = Vendor },
        };
    }

    private static CaseWork Start()
    {
        var started = CaseEngine.Start(For(), new StartRequest("RV-1", "*", OrderedMap.Of(("vendor", DataValue.Of("ACME"))), Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static CaseWork Branch(CaseWork root, string code) => root.Children.Single(child => child.Case.BranchCode == code);

    private static void Complete(CaseWork work, string action, params (string Key, DataValue Value)[] inputs)
    {
        var done = CaseEngine.Complete(For(work), work, work.Tasks.Single(task => task.IsOpen).Id, Reviewer, new ManualAction(action, OrderedMap.Of(inputs)));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
    }

    [Fact]
    public void a_fork_opens_its_branches_and_the_parent_goes_on_when_all_arrive()
    {
        var root = Start();

        Assert.Equal(("REVIEWS", 2, 0), (root.Case.Step, root.Case.JoinExpected, root.Case.JoinArrived));
        Assert.Equal(["FINANCE", "LEGAL"], root.Children.Select(child => child.Case.BranchCode));
        var finance = Branch(root, "FINANCE");
        var legal = Branch(root, "LEGAL");
        Assert.Equal(("FIN_REVIEW", root.Case.Id, root.Case.Id, "REVIEWS", "RV-1", 1), (finance.Case.Step, finance.Case.ParentCaseId, finance.Case.RootCaseId, finance.Case.ParentStep, finance.Case.BusinessKey, finance.Case.Depth));
        Assert.Equal((root.Case.CommandKey, null, true), (finance.Case.CommandKey, finance.Case.OpenSlot, finance.IsNew));
        Assert.Contains("ACME", finance.Case.Data, StringComparison.Ordinal);
        Assert.Equal([FactKind.CaseStarted, FactKind.TaskCreated], legal.Facts.Select(fact => fact.Kind));
        var versions = (root.Case.Version, finance.Case.Version, legal.Case.Version);

        Complete(finance, "FIN_APPROVE", ("finNote", DataValue.Of("within budget")));

        Assert.Equal((CaseStatus.Completed, "APPROVED"), (finance.Case.Status, finance.Case.Outcome));
        Assert.Equal(("REVIEWS", 1), (root.Case.Step, root.Case.JoinArrived));
        Assert.Contains(root.History, line => line.Kind == HistoryKind.ArrivalCounted && line.RefId == finance.Case.Id);
        // The branch and its parent moved their versions; the other branch was not touched.
        Assert.Equal((versions.Item1 + 1, versions.Item2 + 1, versions.Item3), (root.Case.Version, finance.Case.Version, legal.Case.Version));

        Complete(legal, "LEGAL_APPROVE");

        // Both agreed: the parent leaves the fork and calls the vendor check, a case on another definition.
        Assert.Equal("VENDOR", root.Case.Step);
        var check = root.Children.Single(child => child.Case.IsOpen);
        Assert.Equal(("buying.vendor-check", 3, "CHECK", null, "VENDOR"), (check.Case.DefinitionKey, check.Case.DefinitionVersion, check.Case.Step, check.Case.BranchCode, check.Case.ParentStep));
        Assert.Equal("Check ACME", check.Tasks.Single().TitleEn);
        Assert.DoesNotContain("finNote", check.Case.Data, StringComparison.Ordinal);

        Complete(check, "SCORE", ("score", DataValue.Of(7m)));

        Assert.Equal((CaseStatus.Completed, "CLEARED"), (check.Case.Status, check.Case.Outcome));
        Assert.Equal((CaseStatus.Completed, "APPROVED", "DONE"), (root.Case.Status, root.Case.Outcome, root.Case.Step));
        var reported = DataValue.Parse(root.Case.Arrivals);
        Assert.Equal("within budget", (reported.Find("branches", "FINANCE", "finNote") as DataText)?.Value);
        Assert.Equal("APPROVED", (reported.Find("branches", "LEGAL", "outcome") as DataText)?.Value);
        Assert.Equal(("CLEARED", 7m), ((reported.Find("calls", "VENDOR", "outcome") as DataText)?.Value, (reported.Find("calls", "VENDOR", "score") as DataNumber)?.Value));
    }

    [Fact]
    public void a_rejection_ends_the_fork_at_once_and_stops_the_other_branch()
    {
        var root = Start();
        var legal = Branch(root, "LEGAL");

        Complete(Branch(root, "FINANCE"), "FIN_REJECT");

        Assert.Equal((CaseStatus.Completed, "REJECTED", "REFUSED"), (root.Case.Status, root.Case.Outcome, root.Case.Step));
        Assert.Equal(CaseStatus.Cancelled, legal.Case.Status);
        Assert.Equal(WorkTaskStatus.Cancelled, legal.Tasks.Single().Status);
        Assert.Equal("JoinFired", legal.History.Single(line => line.Kind == HistoryKind.CaseCancelled).CommentText);
        Assert.Contains(legal.Facts, fact => fact.Kind == FactKind.CaseCancelled);
        Assert.DoesNotContain(root.Children, child => child.Case.DefinitionKey == "buying.vendor-check");
    }

    [Fact]
    public void leaving_the_fork_or_cancelling_the_root_stops_the_children()
    {
        var stalled = Start();
        var timer = Assert.Single(stalled.Timers);
        Assert.True(CaseEngine.FireTimer(For(stalled, TimeSpan.FromDays(14)), stalled, timer.Id).IsSuccess);
        Assert.Equal((CaseStatus.Completed, "REJECTED"), (stalled.Case.Status, stalled.Case.Outcome));
        Assert.All(stalled.Children, child => Assert.Equal(CaseStatus.Cancelled, child.Case.Status));
        Assert.Equal("ParentMoved", stalled.Children[0].History.Last().CommentText);

        var root = Start();
        var finance = Branch(root, "FINANCE");
        Assert.Equal(WorkflowErrors.Case.NotRoot, Assert.Single(CaseEngine.Cancel(For(finance), finance, "no", Requester).Errors));
        Assert.True(finance.Case.IsOpen);

        Assert.True(CaseEngine.Cancel(For(root), root, "withdrawn", Requester).IsSuccess);
        Assert.Equal(CaseStatus.Cancelled, root.Case.Status);
        Assert.All(root.Children, child => Assert.Equal((CaseStatus.Cancelled, "withdrawn"), (child.Case.Status, child.History.Last().CommentText)));
        Assert.All(root.Children, child => Assert.DoesNotContain(child.Tasks, task => task.IsOpen));
    }

    [Fact]
    public void a_call_without_a_published_definition_refuses_the_command_and_changes_nothing()
    {
        var root = Start();
        Complete(Branch(root, "FINANCE"), "FIN_APPROVE");
        var legal = Branch(root, "LEGAL");
        var context = For(legal);
        var alone = new EngineContext
        {
            Definition = context.Definition, DefinitionId = context.DefinitionId, DefinitionVersion = context.DefinitionVersion, Now = context.Now, Pinned = context.Pinned,
        };

        var refused = CaseEngine.Complete(alone, legal, legal.Tasks.Single().Id, Reviewer, new ManualAction("LEGAL_APPROVE", OrderedMap<DataValue>.Empty));

        Assert.Equal(WorkflowErrors.Action.DataError.Code, Assert.Single(refused.Errors).Code);
        Assert.Contains("buying.vendor-check", refused.Errors[0].Message, StringComparison.Ordinal);
    }
}
