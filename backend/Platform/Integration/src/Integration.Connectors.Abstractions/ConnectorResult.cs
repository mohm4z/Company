namespace Integration.Connectors.Abstractions;

/// <summary>Kinds of <see cref="ConnectorResult{T}"/> (docs/plans/INTEGRATION-PLAN.md §6).</summary>
public enum ConnectorResultKind
{
    Success = 1,

    /// <summary>The vendor refused for a business reason; <c>Code</c> is stable, the caller may switch on it.</summary>
    Rejected = 2,

    /// <summary>Our request is not valid for the vendor (a bug or a contract mismatch); never retried.</summary>
    Invalid = 3,

    /// <summary>May work later (5xx, timeout, connection refused, throttled); retried where the policy allows.</summary>
    TransientFailure = 4,

    /// <summary>Will not work by retrying (bad credentials, removed endpoint).</summary>
    PermanentFailure = 5,
}

/// <summary>
/// What a handler or tester returns. Expected vendor answers are results, not exceptions; the pipeline maps exceptions,
/// HTTP 5xx and timeouts to <see cref="ConnectorResultKind.TransientFailure"/>. Messages and reasons are shown to
/// operators and logged: never put a secret or a full payload in them.
/// </summary>
public sealed record ConnectorResult<T>
{
    private ConnectorResult(ConnectorResultKind kind, T? value, string? code, string? message)
    {
        Kind = kind;
        Value = value;
        Code = code;
        Message = message;
    }

    public ConnectorResultKind Kind { get; }

    public T? Value { get; }

    /// <summary>Stable code of a rejection (<c>tax-number.invalid</c>), or a short reason code of a failure.</summary>
    public string? Code { get; }

    public string? Message { get; }

    public bool IsSuccess => Kind == ConnectorResultKind.Success;

    public static ConnectorResult<T> Success(T value) => new(ConnectorResultKind.Success, value, null, null);

    public static ConnectorResult<T> Rejected(string code, string message) => new(ConnectorResultKind.Rejected, default, code, message);

    public static ConnectorResult<T> Invalid(string message) => new(ConnectorResultKind.Invalid, default, null, message);

    public static ConnectorResult<T> TransientFailure(string reason) => new(ConnectorResultKind.TransientFailure, default, null, reason);

    public static ConnectorResult<T> PermanentFailure(string reason) => new(ConnectorResultKind.PermanentFailure, default, null, reason);
}
