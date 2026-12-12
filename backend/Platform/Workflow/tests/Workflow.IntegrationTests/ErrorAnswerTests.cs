using BB.Domain;
using BB.Web;
using Workflow.Domain;

namespace Workflow.IntegrationTests;

/// <summary>
/// docs/plans/ERROR-HANDLING-PLAN.md phase E4: the four "not permitted" errors are of kind Forbidden, so the platform's
/// <c>ToProblem()</c> answers them 403 (the Api no longer turns a conflict into a 403 by hand), and every Workflow error
/// is a WFL catalog code.
/// </summary>
public sealed class ErrorAnswerTests
{
    public static TheoryData<Error> NotPermitted =>
        [WorkflowErrors.Action.NotPermitted, WorkflowErrors.Task.NotCandidate, WorkflowErrors.Task.NotHolder, WorkflowErrors.Case.StartNotPermitted];

    [Theory]
    [MemberData(nameof(NotPermitted))]
    public void Not_permitted_is_403_with_its_business_code(Error error)
    {
        var problem = Result.Failure(error).ToProblem();

        Assert.Equal(ErrorType.Forbidden, error.Type);
        Assert.Equal(403, problem.StatusCode);
        Assert.Equal([error.Code], (string[])problem.ProblemDetails.Extensions["codes"]!);
        Assert.StartsWith("BUS-", error.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_error_is_a_workflow_catalog_code_and_only_the_four_are_403()
    {
        Assert.All(WorkflowErrors.All, error => Assert.Matches("^(VAL|BUS|SYS)-WFL-[0-9]{4}$", error.Code));
        Assert.Equal(WorkflowErrors.All.Count, WorkflowErrors.All.Select(error => error.Code).Distinct().Count());
        Assert.Equal(
            new[] { WorkflowErrors.Action.NotPermitted, WorkflowErrors.Task.NotCandidate, WorkflowErrors.Task.NotHolder, WorkflowErrors.Case.StartNotPermitted }
                .Select(error => error.Code).Order(),
            WorkflowErrors.All.Where(error => error.Type == ErrorType.Forbidden).Select(error => error.Code).Order());
    }
}
