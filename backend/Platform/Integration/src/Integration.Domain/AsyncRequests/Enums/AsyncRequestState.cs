namespace Integration.Domain.AsyncRequests.Enums;

/// <summary>States of an async request (docs/plans/INTEGRATION-PLAN.md §8).</summary>
public enum AsyncRequestState
{
    Pending = 1,
    WaitingRetry = 2,
    Succeeded = 3,

    /// <summary>The dead-letter state: rejected, permanent failure or out of attempts. Replay or cancel from the dashboard.</summary>
    Failed = 4,

    /// <summary>The connection or binding is disabled: not attempted; resumes when it is enabled again.</summary>
    Paused = 5,
    Cancelled = 6,
}
