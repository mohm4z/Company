namespace BB.Domain;

/// <summary>
/// An aggregate that people edit in forms (round-2 B-01, optimistic concurrency). <see cref="Version"/> starts at 1 and
/// goes up by one with every change a user makes; it is the row's concurrency token (<c>ROW_VERSION</c>), so the
/// <c>UPDATE</c> only succeeds while the row still has the version that was read. The client sends back the version it
/// showed; <see cref="Concurrency.Check"/> turns a stale one into 409 before anything is changed.
/// </summary>
public interface IVersioned
{
    long Version { get; }
}

/// <summary>The optimistic-concurrency check every update use case runs first (round-2 B-01).</summary>
public static class Concurrency
{
    /// <summary>
    /// The 409 a stale edit gets (<c>SYS-PLT-0002</c>, the same code and text as a lost race at save time, which
    /// BB.Observability's exception handler answers).
    /// </summary>
    public static readonly Error Conflict = Errors.PlatformErrorCodes.Concurrency.Conflict.ToError();

    /// <summary>
    /// Success when <paramref name="expectedVersion"/> is the entity's current version; 400 <c>SYS-PLT-0003</c> on the
    /// field <c>Version</c> (the request property; the frontend reads it as <c>version</c>) when the client sent none
    /// (0 or less); 409 when someone saved in between.
    /// </summary>
    public static Result Check(IVersioned entity, long? expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (expectedVersion is not > 0)
        {
            return Result.Failure(Errors.PlatformErrorCodes.Concurrency.VersionRequired.ToError());
        }

        return expectedVersion == entity.Version ? Result.Success() : Result.Failure(Conflict);
    }
}
