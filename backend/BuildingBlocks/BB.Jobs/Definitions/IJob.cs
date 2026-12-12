using BB.Jobs.Execution;

namespace BB.Jobs.Definitions;

/// <summary>
/// A business job (docs/plans/BACKGROUND-JOBS-PLAN.md §6, D3): a thin class in the worker that maps its input and calls a use
/// case of the service's own Application layer. Registered with <see cref="JobsBuilder.Add{TJob, TInput}"/> under a
/// <see cref="JobDefinition"/>; resolved from a DI scope of its own for every run.
/// </summary>
/// <typeparam name="TInput">
/// The input record, serialized as JSON in the stored job. Only add optional members to it once released
/// (docs/reference/EVENT-COMPATIBILITY.md): queued runs keep their JSON across upgrades. Never put secrets in it.
/// </typeparam>
public interface IJob<in TInput>
    where TInput : class
{
    /// <summary>
    /// Runs the job once. Check <paramref name="cancellationToken"/> between batches: it fires when the run times out,
    /// is cancelled by an operator, or the server stops. Runs are at-least-once: make the effects idempotent (batches
    /// with checkpoints, business effects keyed by <see cref="JobContext.OperationId"/>).
    /// </summary>
    Task ExecuteAsync(TInput input, JobContext context, CancellationToken cancellationToken);
}
