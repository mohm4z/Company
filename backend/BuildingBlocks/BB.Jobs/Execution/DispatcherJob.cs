using Hangfire.Common;

namespace BB.Jobs.Execution;

/// <summary>
/// The one method Hangfire stores for every run (D7): <c>JobDispatcher.RunAsync(definitionId, inputJson, null,
/// CancellationToken.None)</c> on the definition's queue. Storage never holds a business type name, so queued runs
/// survive renames and rolling upgrades.
/// </summary>
internal static class DispatcherJob
{
    public static Job Create(string definitionId, string inputJson, string queue) =>
        Job.FromExpression<JobDispatcher>(d => d.RunAsync(definitionId, inputJson, null, CancellationToken.None), queue);

    /// <summary>True for a dispatcher job, with its definition id and input.</summary>
    public static bool TryRead(Job? job, out string definitionId, out string? inputJson)
    {
        if (job is not null
            && job.Type == typeof(JobDispatcher)
            && job.Method.Name == nameof(JobDispatcher.RunAsync)
            && job.Args.Count >= 2
            && job.Args[0] is string id)
        {
            definitionId = id;
            inputJson = job.Args[1] as string;
            return true;
        }

        definitionId = string.Empty;
        inputJson = null;
        return false;
    }
}
