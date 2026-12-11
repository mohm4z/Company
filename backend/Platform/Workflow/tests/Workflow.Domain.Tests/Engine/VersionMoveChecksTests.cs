using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A running case follows a version move only when what it holds and waits for means the same in the other
/// version: nothing is converted on the way (docs/WORKFLOW-PLAN.md, version moves).
/// </summary>
public sealed class VersionMoveChecksTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid V1 = Guid.NewGuid();
    private static readonly Guid V2 = Guid.NewGuid();
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static EngineContext At(CompiledDefinition first) => new()
    {
        Definition = first,
        DefinitionId = V1,
        DefinitionVersion = 1,
        Now = Now,
        Pinned = new Dictionary<Guid, PinnedDefinition> { [V1] = new(V1, 1, first) },
    };

    private static CaseWork Start(CompiledDefinition first, params (string Key, DataValue Value)[] variables)
    {
        var started = CaseEngine.Start(At(first), new StartRequest("VM-1", "*", OrderedMap.Of(variables), Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static VersionMove To(CompiledDefinition second) => new(Guid.NewGuid(), V1, new PinnedDefinition(V2, 2, second), new Dictionary<string, string>());

    private static string Changed(string document, string old, string @new)
    {
        Assert.Contains(old, document, StringComparison.Ordinal);
        return document.Replace(old, @new, StringComparison.Ordinal);
    }

    [Fact]
    public void a_case_without_a_variable_the_other_version_requires_stays()
    {
        var first = Compile(SampleDocuments.Settlement);
        var second = Compile(Changed(SampleDocuments.Settlement,
            "\"variables\": { \"receipt\": { \"type\": \"object\" } }",
            "\"variables\": { \"receipt\": { \"type\": \"object\" }, \"invoice\": { \"type\": \"string\", \"required\": true } }"));
        var work = Start(first);

        var problem = Assert.Single(CaseEngine.VersionMoveProblems(At(first), work, To(second)));
        Assert.Contains("'invoice' is required in version 2", problem, StringComparison.Ordinal);

        var refused = Assert.Single(CaseEngine.ChangeVersion(At(first), work, To(second), Requester).Errors);
        Assert.Equal(WorkflowErrors.Migration.NotMovable.Code, refused.Code);
        Assert.Equal(V1, work.Case.DefinitionId);
    }

    [Fact]
    public void a_case_whose_value_does_not_fit_the_other_version_stays()
    {
        var first = Compile(SampleDocuments.Committee);
        var narrow = Compile(Changed(SampleDocuments.Committee, "\"note\": { \"type\": \"string\" }", "\"note\": { \"type\": \"string\", \"maxLength\": 3 }"));
        var work = Start(first, ("note", DataValue.Of("a long note")));

        Assert.Contains("variable 'note' does not fit version 2", Assert.Single(CaseEngine.VersionMoveProblems(At(first), work, To(narrow))), StringComparison.Ordinal);

        // A case that holds a value the other version accepts follows.
        Assert.Empty(CaseEngine.VersionMoveProblems(At(first), Start(first, ("note", DataValue.Of("ok"))), To(narrow)));
    }

    [Fact]
    public void open_ballots_do_not_follow_to_a_version_that_counts_the_votes_in_another_way()
    {
        var first = Compile(SampleDocuments.Committee);
        var second = Compile(Changed(SampleDocuments.Committee, "\"REJECT\": { \"count\": 2 }", "\"REJECT\": { \"count\": 1 }"));
        var work = Start(first);
        Assert.Equal(3, work.Tasks.Count(task => task.IsOpen));

        var problem = Assert.Single(CaseEngine.VersionMoveProblems(At(first), work, To(second)));
        Assert.Contains("Step 'VOTE' counts its votes in another way", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void a_case_that_waits_for_its_branches_does_not_follow_to_another_join()
    {
        var first = Compile(SuspendedDeliveryTests.Pair);
        var second = Compile(Changed(SuspendedDeliveryTests.Pair, "\"join\": \"all\"", "\"join\": \"any\""));
        var work = Start(first);
        Assert.Equal(("BOTH", 2), (work.Case.Step, work.Case.JoinExpected));

        var problem = Assert.Single(CaseEngine.VersionMoveProblems(At(first), work, To(second)));
        Assert.Contains("Step 'BOTH' joins its branches in another way", problem, StringComparison.Ordinal);
        Assert.Equal(WorkflowErrors.Migration.NotMovable.Code, Assert.Single(CaseEngine.ChangeVersion(At(first), work, To(second), Requester).Errors).Code);
        Assert.Equal(2, work.Case.JoinExpected);
    }

    [Fact]
    public void a_message_that_waits_for_a_case_must_still_be_declared()
    {
        var first = Compile(SuspendedDeliveryTests.Pair);
        var second = Compile(Changed(SuspendedDeliveryTests.Pair, "\"go\"", "\"proceed\""));

        // A case that only waits follows: it will wait for the message of the other version.
        Assert.Empty(CaseEngine.VersionMoveProblems(At(first), Start(first), To(second)));

        // One that accepted a message while it was suspended does not: the message would be dropped unseen.
        var work = Start(first);
        Assert.True(CaseEngine.Suspend(At(first), work, "audit", Requester).IsSuccess);
        var go = new IncomingMessage(Guid.NewGuid(), "go", new DataMap(OrderedMap<DataValue>.Empty));
        Assert.Equal(DeliveryOutcome.Kept, CaseEngine.Deliver(At(first), work, go).Value);

        var problem = Assert.Single(CaseEngine.VersionMoveProblems(At(first), work, To(second)));
        Assert.Contains("Message 'go' waits for the case and is not declared in version 2", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void a_case_follows_to_a_version_that_changes_nothing_it_holds_or_waits_for()
    {
        var first = Compile(SuspendedDeliveryTests.Pair);
        var second = Compile(Changed(SuspendedDeliveryTests.Pair, "\"en\": \"Pair\"", "\"en\": \"Pair, renamed\""));
        var work = Start(first);

        Assert.Empty(CaseEngine.VersionMoveProblems(At(first), work, To(second)));
        var moved = CaseEngine.ChangeVersion(At(first), work, To(second), Requester);

        Assert.True(moved.IsSuccess, string.Join("; ", moved.Errors));
        Assert.All(work.Tree(), member => Assert.Equal(V2, member.Case.DefinitionId));
    }
}
