namespace Workflow.Application.Realtime;

/// <summary>
/// The realtime topic of the Workflow service (docs/plans/WORKFLOW-PLAN.md §0 and §8): in the unit of work of a change, a thin
/// "changed" message goes through the outbox to each person the task concerns, and their task lists refetch. Declared
/// with its permission in <c>Workflow.Api</c>. It is the only one: the plan has no realtime topic for cases.
/// </summary>
public static class WorkflowRealtime
{
    /// <summary>A task was created, assigned, released or closed. Always addressed to a person, never to everyone.</summary>
    public const string Tasks = "workflow.tasks";
}
