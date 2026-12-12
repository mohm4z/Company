namespace Workflow.Contracts.Commands;

/// <summary>
/// Tells the directory what the sending client system knows about a person: the groups the person is in and the
/// person's managers (docs/plans/WORKFLOW-PLAN.md §6.3 and §6.5), on <see cref="WorkflowTopics.Commands"/>. Built with
/// <see cref="WorkflowCommands.UpsertPerson"/>. The directory is written per source: the command replaces exactly the
/// group and manager rows this client wrote for the person and leaves those of other clients alone. Its
/// <paramref name="CommandKey"/> is <see cref="WorkflowKeys.Person"/>. The first three fields are those of every
/// command (<see cref="StartCase"/>).
/// </summary>
/// <param name="Subject">The person: the platform user id.</param>
/// <param name="DisplayName">The name to show for the person; optional.</param>
/// <param name="Groups">The groups the person is in, as this client knows them.</param>
/// <param name="Managers">The managers of the person, as this client knows them.</param>
public sealed record UpsertPerson(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid Subject,
    string? DisplayName,
    IReadOnlyList<PersonGroup> Groups,
    IReadOnlyList<PersonManager> Managers) : IWorkflowCommand;
