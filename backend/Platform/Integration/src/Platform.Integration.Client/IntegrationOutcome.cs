namespace Platform.Integration.Client;

/// <summary>The outcome of a sync capability call (docs/plans/INTEGRATION-PLAN.md D7, §7). Only <see cref="Success"/> lets the caller continue.</summary>
public enum IntegrationOutcome
{
    /// <summary>The vendor answered and the connector mapped the answer: <c>Value</c> is set.</summary>
    Success = 1,

    /// <summary>The vendor refused for a business reason: <c>Rejection</c> has a stable code. Suggested HTTP: 422.</summary>
    Rejected = 2,

    /// <summary>Our request failed the contract's validation: a bug in the caller. Suggested HTTP: 500.</summary>
    Invalid = 3,

    /// <summary>The connection or binding is disabled in the dashboard. Suggested HTTP: 503.</summary>
    Disabled = 4,

    /// <summary>No binding or connection for the capability in this environment. Suggested HTTP: 503.</summary>
    NotConfigured = 5,

    /// <summary>Nobody could answer: the vendor is down, its circuit is open, or Integration is unreachable. Suggested HTTP: 503.</summary>
    Unavailable = 6,

    /// <summary>No answer within the deadline; see <c>OutcomeUnknown</c> for writes. Suggested HTTP: 504 / 503.</summary>
    Timeout = 7,

    /// <summary>This service may not use the capability (Integration:Callers, scope): a configuration error. Suggested HTTP: 500.</summary>
    Forbidden = 8,
}
