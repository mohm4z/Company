namespace Integration.Domain.Calls.Enums;

/// <summary>The outcome of a call as Integration decided it (docs/plans/INTEGRATION-PLAN.md D7, §7).</summary>
public enum CallOutcome
{
    Success = 1,
    Rejected = 2,
    Invalid = 3,
    Disabled = 4,
    NotConfigured = 5,
    Unavailable = 6,
    Timeout = 7,
    Forbidden = 8,
}
