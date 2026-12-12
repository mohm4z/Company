using BB.Domain;

namespace Workflow.Application.Ports;

/// <summary>
/// A save was asked for a value that cannot fit its column. The command pipeline refuses such a value itself, with a
/// validation problem; this is the last guard, for a save that did not pass it: the database never sees the value,
/// on any database, and the failure names the field.
/// </summary>
public sealed class ValueTooLongException(Error error) : InvalidOperationException(error?.Message)
{
    public Error Error { get; } = error ?? throw new ArgumentNullException(nameof(error));
}
