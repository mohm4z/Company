using BB.Domain;
using Integration.Application.Abstractions;
using Integration.Domain.Errors;

namespace Integration.Application.Features.Maintenance;

/// <summary>
/// Command: delete <c>INT_CALLS</c> rows (the calls log with its masked bodies) older than
/// <paramref name="OlderThanDays"/> days, <paramref name="BatchSize"/> rows per commit (D19: 30 days). Run by the
/// <c>integration.calls.purge</c> job.
/// </summary>
public sealed record PurgeCallsCommand(int OlderThanDays = PurgeCallsCommand.DefaultOlderThanDays, int BatchSize = RetentionLimits.DefaultBatchSize)
{
    public const int DefaultOlderThanDays = 30;
    public const string CallsStep = "calls";
}

/// <summary>Handles <see cref="PurgeCallsCommand"/> through <see cref="IIntegrationRetention"/>.</summary>
public sealed class PurgeCallsCommandHandler(IIntegrationRetention retention, IClock clock)
{
    public async Task<Result<RetentionResult>> Handle(
        PurgeCallsCommand command, Func<RetentionProgress, CancellationToken, Task>? onProgress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var valid = RetentionLimits.Validate(
            IntegrationErrorCodes.PurgeCalls.OlderThanDays.OutOfRange, IntegrationErrorCodes.PurgeCalls.BatchSize.OutOfRange, command.OlderThanDays, command.BatchSize);
        if (valid.IsFailure)
        {
            return Result.Failure<RetentionResult>([.. valid.Errors]);
        }

        var cutoff = clock.UtcNow.AddDays(-command.OlderThanDays);
        var calls = await BatchPurge.RunAsync(PurgeCallsCommand.CallsStep, retention.DeleteCallsAsync, cutoff, command.BatchSize, onProgress, cancellationToken);
        return new RetentionResult(cutoff, new Dictionary<string, long> { [PurgeCallsCommand.CallsStep] = calls });
    }
}
