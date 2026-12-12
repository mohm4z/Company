namespace Workflow.Domain.Engine;

/// <summary>The accepted input that must run again on the original case and visit after a data fault.</summary>
public sealed record ParkedFact(string Kind, Guid Id, string? Data = null, string? Name = null, bool Retry = false)
{
    public const string CompletedJob = "JobCompleted";
    public const string FailedJob = "JobFailed";
    public const string Delivery = "Message";
    public const string DueTimer = "Timer";
}
