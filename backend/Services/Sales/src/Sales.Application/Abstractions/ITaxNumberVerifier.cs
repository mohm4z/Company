namespace Sales.Application.Abstractions;

/// <summary>
/// Asks the tax registry about a tax number and waits for the answer (docs/plans/INTEGRATION-PLAN.md §16 flow 1). Implemented
/// in Infrastructure over Integration's <c>party-verification.verify</c> capability; the use case never sees Integration.
/// </summary>
public interface ITaxNumberVerifier
{
    Task<TaxNumberCheck> VerifyAsync(string taxNumber, CancellationToken cancellationToken);
}

public enum TaxNumberCheckOutcome
{
    /// <summary>The registry confirmed the number.</summary>
    Valid = 1,

    /// <summary>The registry answered: the number is not valid (or the vendor refused it).</summary>
    Invalid = 2,

    /// <summary>No answer could be had: Integration, the connection or the registry is unavailable, disabled or not set up.</summary>
    Unavailable = 3,

    /// <summary>No answer within the deadline.</summary>
    TimedOut = 4,
}

/// <param name="LegalName">The registry's legal name, on <see cref="TaxNumberCheckOutcome.Valid"/>.</param>
/// <param name="ErrorId">The error id of a failed check (Integration's, or the client's), for the user's message.</param>
public sealed record TaxNumberCheck(TaxNumberCheckOutcome Outcome, string? LegalName = null, string? ErrorId = null);
