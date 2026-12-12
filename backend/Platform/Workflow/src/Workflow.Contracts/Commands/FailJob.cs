namespace Workflow.Contracts.Commands;

/// <summary>
/// Reports that an attempt of a job failed (docs/plans/WORKFLOW-PLAN.md §6.3 and §6.4), on
/// <see cref="WorkflowTopics.Commands"/>. Built with <see cref="WorkflowCommands.FailJob"/>. Its
/// <paramref name="CommandKey"/> is the <c>CommandKey</c> of the <c>JobCreated</c> event that offered the job. The first
/// three fields are those of every command (<see cref="StartCase"/>).
/// </summary>
/// <param name="JobId">The job, as <c>JobCreated</c> named it.</param>
/// <param name="Attempt">
/// The attempt that failed, as <c>JobCreated</c> numbered it. A failure of an attempt that is no longer the current one
/// is refused.
/// </param>
/// <param name="ErrorCode">A code for what went wrong, in the words of the client system; a definition can route on it.</param>
/// <param name="Message">What went wrong, for the people who operate the process; optional.</param>
/// <param name="Retry">True asks for another attempt.</param>
public sealed record FailJob(
    Guid CommandId,
    string Client,
    string CommandKey,
    Guid JobId,
    int Attempt,
    string ErrorCode,
    string? Message,
    bool Retry) : IWorkflowCommand;
