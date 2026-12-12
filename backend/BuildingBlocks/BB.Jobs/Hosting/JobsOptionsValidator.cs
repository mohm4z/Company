using Microsoft.Extensions.Options;

namespace BB.Jobs.Hosting;

/// <summary>
/// Checked at start: the storage options through the provider's own <c>OracleStorageOptions.Validate()</c> (so a
/// <c>SlidingInvisibilityTimeout</c> not below <c>InvisibilityTimeout</c> stops the worker), and the ranges of the rest.
/// </summary>
internal sealed class JobsOptionsValidator : IValidateOptions<JobsOptions>
{
    public ValidateOptionsResult Validate(string? name, JobsOptions options)
    {
        var errors = new List<string>();
        var section = JobsOptions.SectionName;
        var storage = options.Storage;
        var server = options.Server;
        var history = options.History;

        try
        {
            _ = JobStorageTarget.StorageOptions(storage, storage.SchemaName, storage.TablePrefix);
        }
        catch (ArgumentException ex)
        {
            errors.Add($"'{section}:Storage' is not valid: {ex.Message}");
        }

        if (storage.MinPoolSize < 0 || storage.MaxPoolSize is < 1 or > 500 || storage.MinPoolSize > storage.MaxPoolSize)
        {
            errors.Add($"'{section}:Storage': pool sizes must satisfy 0 <= MinPoolSize <= MaxPoolSize <= 500.");
        }

        Positive(errors, storage.JobExpiration, $"{section}:Storage:{nameof(JobStorageSettings.JobExpiration)}");
        Positive(errors, storage.CommandTimeout, $"{section}:Storage:{nameof(JobStorageSettings.CommandTimeout)}");
        Positive(errors, storage.ConnectionLifetime, $"{section}:Storage:{nameof(JobStorageSettings.ConnectionLifetime)}");
        Positive(errors, storage.MigrationTimeout, $"{section}:Storage:{nameof(JobStorageSettings.MigrationTimeout)}");
        Positive(errors, storage.ReadinessTimeout, $"{section}:Storage:{nameof(JobStorageSettings.ReadinessTimeout)}");

        if (server.WorkerCount is < 1 or > 100)
        {
            errors.Add($"'{section}:Server:{nameof(JobServerSettings.WorkerCount)}' must be between 1 and 100.");
        }

        Positive(errors, server.SchedulePollingInterval, $"{section}:Server:{nameof(JobServerSettings.SchedulePollingInterval)}");
        Positive(errors, server.CancellationCheckInterval, $"{section}:Server:{nameof(JobServerSettings.CancellationCheckInterval)}");
        Positive(errors, server.ShutdownTimeout, $"{section}:Server:{nameof(JobServerSettings.ShutdownTimeout)}");
        Positive(errors, server.StatisticsInterval, $"{section}:Server:{nameof(JobServerSettings.StatisticsInterval)}");
        Positive(errors, server.RegistrationRetryDelay, $"{section}:Server:{nameof(JobServerSettings.RegistrationRetryDelay)}");
        Positive(errors, server.ScheduleSyncInterval, $"{section}:Server:{nameof(JobServerSettings.ScheduleSyncInterval)}");
        if (server.StopTimeout < TimeSpan.Zero || server.StopTimeout > server.ShutdownTimeout)
        {
            errors.Add($"'{section}:Server:{nameof(JobServerSettings.StopTimeout)}' must be between 0 and ShutdownTimeout.");
        }

        if (history.Days < 1)
        {
            errors.Add($"'{section}:History:{nameof(JobHistorySettings.Days)}' must be at least 1.");
        }

        if (history.PurgeBatchSize is < 1 or > 10_000)
        {
            errors.Add($"'{section}:History:{nameof(JobHistorySettings.PurgeBatchSize)}' must be between 1 and 10,000.");
        }

        Positive(errors, history.ReconcileInterval, $"{section}:History:{nameof(JobHistorySettings.ReconcileInterval)}");
        if (history.ReconcileBatchSize is < 1 or > 1000)
        {
            errors.Add($"'{section}:History:{nameof(JobHistorySettings.ReconcileBatchSize)}' must be between 1 and 1,000.");
        }

        if (history.ProgressInterval < TimeSpan.Zero)
        {
            errors.Add($"'{section}:History:{nameof(JobHistorySettings.ProgressInterval)}' must not be negative.");
        }

        var submissions = options.Submissions;
        Positive(errors, submissions.ReconcileInterval, $"{section}:Submissions:{nameof(JobSubmissionSettings.ReconcileInterval)}");
        if (submissions.ReconcileAfter < TimeSpan.Zero)
        {
            errors.Add($"'{section}:Submissions:{nameof(JobSubmissionSettings.ReconcileAfter)}' must not be negative.");
        }

        if (submissions.ReconcileBatchSize is < 1 or > 1000)
        {
            errors.Add($"'{section}:Submissions:{nameof(JobSubmissionSettings.ReconcileBatchSize)}' must be between 1 and 1,000.");
        }

        // A replay of an Idempotency-Key must find its submission at least as long as the HTTP store keeps the key.
        if (submissions.Retention < TimeSpan.FromDays(1))
        {
            errors.Add($"'{section}:Submissions:{nameof(JobSubmissionSettings.Retention)}' must be at least one day.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void Positive(List<string> errors, TimeSpan value, string key)
    {
        if (value <= TimeSpan.Zero)
        {
            errors.Add($"'{key}' must be positive.");
        }
    }
}
