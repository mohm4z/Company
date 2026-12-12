using Platform.Notification.Client.Topics;
using Workflow.Application.Realtime;

namespace Workflow.Api.Permissions;

/// <summary>
/// The realtime topic of the Workflow service and who may subscribe (docs/plans/WORKFLOW-PLAN.md §8;
/// docs/plans/CACHING-REALTIME-PLAN.md §6, decision D12): the permission of the task lists it refreshes. Published to
/// Notification at startup. An administrator of tasks also holds <see cref="WorkflowPermissions.TasksWork"/>, so one
/// permission is enough.
/// </summary>
public static class WorkflowRealtimeTopics
{
    public const string Service = "workflow";

    public static void Declare(RealtimeTopicsRegistry topics) => topics
        .Topic(WorkflowRealtime.Tasks, WorkflowPermissions.TasksWork);
}
