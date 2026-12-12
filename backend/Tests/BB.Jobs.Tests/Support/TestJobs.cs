using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;

namespace BB.Jobs.Tests.Support;

/// <param name="Items">Items to "process", one progress report each.</param>
/// <param name="DelayMs">Wait per item.</param>
/// <param name="FailTimes">Attempts (from 1) that fail before one succeeds.</param>
/// <param name="SafeFailure">Fail with a <see cref="JobFailedException"/> (message shown) instead of an arbitrary exception.</param>
public sealed record WorkInput(
    [property: Range(0, 1000)] int Items = 3,
    int DelayMs = 10,
    int FailTimes = 0,
    bool SafeFailure = false);

/// <summary>Reports progress per item, fails on the first <see cref="WorkInput.FailTimes"/> attempts.</summary>
public sealed class WorkJob(JobRecorder recorder) : IJob<WorkInput>
{
    public const string SecretMessage = "secret detail: password=hunter2";
    public const string SafeMessage = "The upstream file is not there yet.";

    public async Task ExecuteAsync(WorkInput input, JobContext context, CancellationToken cancellationToken)
    {
        recorder.Started.Enqueue(Snapshot.Of(context));
        if (context.Attempt <= input.FailTimes)
        {
            throw input.SafeFailure ? new JobFailedException(SafeMessage) : new InvalidOperationException(SecretMessage);
        }

        for (var item = 1; item <= input.Items; item++)
        {
            await Task.Delay(input.DelayMs, cancellationToken);
            await context.ReportProgressAsync("items", item, input.Items, cancellationToken: cancellationToken);
        }

        recorder.Finished.Enqueue(Snapshot.Of(context));
    }
}

public sealed record RefuseInput(int Limit = 10);

/// <summary>Calls a "use case" that refuses (docs/plans/ERROR-HANDLING-PLAN.md E5: a failed Result's code lands on the run).</summary>
public sealed class RefuseJob : IJob<RefuseInput>
{
    public static readonly BB.Domain.ErrorCode LimitExceeded = new(
        BB.Domain.Errors.PlatformErrorCodes.Dependency.Rejected.Code, "Test.LimitExceeded", BB.Domain.ErrorType.Unprocessable, null, "The batch is over the limit of {limit}.", ["limit"]);

    public Task ExecuteAsync(RefuseInput input, JobContext context, CancellationToken cancellationToken)
    {
        BB.Domain.Result.Failure(LimitExceeded.ToError(("limit", input.Limit))).ThrowIfFailed();
        return Task.CompletedTask;
    }
}

public sealed record WaitInput(int Ms = 30_000);

/// <summary>Waits (honouring the token), for overlap, timeout and cancel tests.</summary>
public sealed class WaitJob(JobRecorder recorder) : IJob<WaitInput>
{
    public async Task ExecuteAsync(WaitInput input, JobContext context, CancellationToken cancellationToken)
    {
        recorder.Started.Enqueue(Snapshot.Of(context));
        try
        {
            await Task.Delay(input.Ms, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            recorder.Cancelled.Enqueue(Snapshot.Of(context));
            throw;
        }

        recorder.Finished.Enqueue(Snapshot.Of(context));
    }
}

/// <summary>What the test jobs saw of their runs.</summary>
public sealed class JobRecorder
{
    public ConcurrentQueue<Snapshot> Started { get; } = new();

    public ConcurrentQueue<Snapshot> Finished { get; } = new();

    public ConcurrentQueue<Snapshot> Cancelled { get; } = new();
}

public sealed record Snapshot(string RunId, string DefinitionId, int Attempt, Guid OperationId, string? RequestedBy, History.JobTrigger Trigger)
{
    public static Snapshot Of(JobContext context) =>
        new(context.RunId, context.DefinitionId, context.Attempt, context.OperationId, context.RequestedBy, context.Trigger);
}

/// <summary>Definitions of the test service <c>test</c>.</summary>
public static class TestDefinitions
{
    public static JobDefinition Work(string id, int retries = 0, bool allowConcurrent = true) => new()
    {
        Id = id,
        Name = "Work",
        NameAr = "عمل",
        Retries = retries,
        RetryDelaysSeconds = [1],
        AllowConcurrent = allowConcurrent,
    };

    public static JobDefinition Wait(string id, TimeSpan? timeout = null, bool allowConcurrent = true) => new()
    {
        Id = id,
        Name = "Wait",
        NameAr = "انتظار",
        Retries = 0,
        AllowConcurrent = allowConcurrent,
        Timeout = timeout ?? TimeSpan.FromMinutes(5),
    };
}
