namespace Workflow.Contracts.Events;

/// <summary>
/// A definition asks that people be notified (docs/plans/WORKFLOW-PLAN.md §6.2), on <see cref="WorkflowTopics.Tasks"/>. The
/// engine only raises the request: delivering it is the client system's business. The first ten fields are those of
/// every case, task and job event (<see cref="CaseStarted"/>).
/// </summary>
/// <param name="TaskId">The task the notification is about; null when it is about no task.</param>
/// <param name="Template">The template the definition names for the notification.</param>
/// <param name="Recipients">The people to notify.</param>
public sealed record TaskNotificationRequested(
    Guid CaseId,
    Guid RootCaseId,
    Guid? ParentCaseId,
    string? BranchCode,
    string DefinitionKey,
    int DefinitionVersion,
    string? BusinessKey,
    string CommandKey,
    long CaseSeq,
    DateTime OccurredAtUtc,
    Guid? TaskId,
    string Template,
    IReadOnlyList<NotificationRecipient> Recipients);
