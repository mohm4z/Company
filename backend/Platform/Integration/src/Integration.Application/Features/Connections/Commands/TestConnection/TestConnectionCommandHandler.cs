using BB.Application.Security;
using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;

namespace Integration.Application.Features.Connections.Commands.TestConnection;

/// <summary>
/// Runs the connector's tester against the connection (enabled or not: operators test before they enable) and records
/// the run in the calls log (direction <c>Test</c>).
/// </summary>
public sealed class TestConnectionCommandHandler(
    IConnectionRepository connections, IConnectionTestRunner runner, ICallRepository calls, IUnitOfWork unitOfWork, IClock clock, ICurrentUser user)
{
    public const string Operation = "test";

    public async Task<Result<ConnectionTestResultDto>> Handle(string id, CancellationToken cancellationToken)
    {
        if (!await connections.ExistsAsync(id, cancellationToken))
        {
            return ConnectionErrors.NotFound(id);
        }

        var callId = Guid.NewGuid();
        var run = await runner.RunAsync(id, callId, cancellationToken);
        calls.Add(Call.Record(
            callId, CallDirection.Test, Operation, id, Actor.Of(user), run.Outcome, run.DurationMs, clock.UtcNow,
            errorId: run.ErrorId, traceId: System.Diagnostics.Activity.Current?.TraceId.ToString(), detail: run.Detail));
        // The run already happened: record it even if the operator has gone away.
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        return new ConnectionTestResultDto(run.Outcome, run.Detail, run.DurationMs, callId, run.ErrorId);
    }
}
