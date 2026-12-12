using Integration.Domain.Calls.Enums;

namespace Integration.Application.Features.Calls.Queries;

/// <summary>Filters of the calls log; every one is optional and they combine with AND.</summary>
/// <param name="FromUtc">Calls at or after this time.</param>
/// <param name="ToUtc">Calls before this time.</param>
public sealed record CallFilter(
    string? ConnectionId = null,
    string? Operation = null,
    CallDirection? Direction = null,
    CallOutcome? Outcome = null,
    string? Caller = null,
    string? CorrelationId = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null);

/// <summary>One page of the calls log, newest first.</summary>
public sealed record ListCallsQuery(CallFilter Filter, string? Cursor, int PageSize = 50);
