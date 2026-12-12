namespace Workflow.Contracts.Commands;

/// <summary>
/// Tells the directory whether a person is available for work: active or not, the period the person is away, and the
/// deputy who stands in meanwhile (docs/plans/WORKFLOW-PLAN.md §6.3 and §6.5), on <see cref="WorkflowTopics.Commands"/>. Built
/// with <see cref="WorkflowCommands.SetAvailability"/>. These are facts about the person, not about a source: the
/// service takes them from one client only. Its <paramref name="CommandKey"/> is <see cref="WorkflowKeys.Person"/>. The
/// first three fields are those of every command (<see cref="StartCase"/>).
/// </summary>
/// <param name="Subject">The person: the platform user id.</param>
/// <param name="Active">Whether the person takes part in work at all.</param>
/// <param name="AwayFrom">The moment the person's absence begins.</param>
/// <param name="AwayUntil">The moment the person's absence ends.</param>
/// <param name="Deputy">The person who stands in while this one is away: the platform user id.</param>
public sealed record SetAvailability(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid Subject,
    bool? Active,
    DateTimeOffset? AwayFrom,
    DateTimeOffset? AwayUntil,
    Guid? Deputy) : IWorkflowCommand;
