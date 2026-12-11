using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A case action names the step visit it was offered at: an action sent from a screen the case has left is refused,
/// also when the next step offers an action of the same code (docs/WORKFLOW-PLAN.md §5.2, step 1).
/// </summary>
public sealed class StaleCaseActionTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));

    private static EngineContext At(CompiledDefinition definition) => new()
    {
        Definition = definition,
        DefinitionId = Guid.Parse("d0000000-0000-0000-0000-000000000001"),
        DefinitionVersion = 1,
        Now = Now,
    };

    private static CompiledDefinition Signing()
    {
        var parsed = DefinitionParser.Parse(SampleDocuments.Signing);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    [Fact]
    public void an_action_sent_from_a_step_the_case_has_left_is_not_taken_by_the_next_step()
    {
        var signing = Signing();
        var started = CaseEngine.Start(At(signing), new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var work = started.Value;
        Assert.Equal("FIRST", work.Case.Step);
        var approve = new ManualAction("APPROVE", OrderedMap<DataValue>.Empty);

        // Two screens show the first step. One approves.
        var seen = work.Case.StepVisit;
        Assert.True(CaseEngine.Act(At(signing), work, Requester, approve, seen).IsSuccess);
        Assert.Equal("SECOND", work.Case.Step);

        // The other sends the same approval, of the same code, from the old screen: the second step is not approved by it.
        Assert.Equal(WorkflowErrors.Action.StepMoved, Assert.Single(CaseEngine.Act(At(signing), work, Requester, approve, seen).Errors));
        Assert.Equal(("SECOND", CaseStatus.Running), (work.Case.Step, work.Case.Status));

        // A visit the case has not reached is no better.
        Assert.Equal(WorkflowErrors.Action.StepMoved, Assert.Single(CaseEngine.Act(At(signing), work, Requester, approve, work.Case.StepVisit + 1).Errors));

        // Read again, the action is taken at the step that offers it now.
        Assert.True(CaseEngine.Act(At(signing), work, Requester, approve, work.Case.StepVisit).IsSuccess);
        Assert.Equal(("DONE", CaseStatus.Completed), (work.Case.Step, work.Case.Status));
    }
}
