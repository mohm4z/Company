namespace Integration.Domain.Calls.Enums;

public enum CallDirection
{
    Sync = 1,
    AsyncAttempt = 2,
    InboundEvent = 3,
    InboundQuery = 4,

    /// <summary>"Test connection" from the dashboard.</summary>
    Test = 5,
}
