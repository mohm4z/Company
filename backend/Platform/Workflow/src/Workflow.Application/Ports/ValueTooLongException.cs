namespace Workflow.Application.Ports;

/// <summary>
/// A text about to be saved is longer than its column. The store raises it before the database is asked, so the
/// outcome is the same on SQLite and on Oracle, and a command answers it as an input that is not valid.
/// </summary>
public sealed class ValueTooLongException(string field, int length, int limit)
    : Exception($"The value of '{field}' has {length} characters; at most {limit} fit.")
{
    public string Field { get; } = field;

    public int Length { get; } = length;

    public int Limit { get; } = limit;
}
