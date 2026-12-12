using Integration.Domain.Calls.Enums;

namespace Integration.Application.Features.Connections.Commands.TestConnection;

/// <summary>The result of "Test connection": outcome, how long it took, the calls-log row and, on failure, the error id.</summary>
public sealed record ConnectionTestResultDto(CallOutcome Outcome, string? Detail, int DurationMs, Guid CallId, string? ErrorId);
