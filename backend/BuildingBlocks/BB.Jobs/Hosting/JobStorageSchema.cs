using Hangfire.Oracle.Core.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Oracle.ManagedDataAccess.Client;

namespace BB.Jobs.Hosting;

/// <summary>
/// The <c>HF_</c> objects of the worker's schema: installed or upgraded by <c>--migrate</c> (D11), and checked by the
/// readiness probe.
/// </summary>
public static partial class JobStorageSchema
{
    /// <summary>
    /// Installs or upgrades the <c>HF_</c> objects to <see cref="OracleSchemaManager.CurrentSchemaVersion"/> (idempotent):
    /// what <c>&lt;Service&gt;.Worker --migrate</c> runs as the Helm pre-install/pre-upgrade Job, and what a worker may
    /// run at start in Development. Stop the old workers first when the version changes (the provider's upgrade rule).
    /// A schema newer than this build supports is refused before any change
    /// (<see cref="SchemaVersionNotSupportedException"/>), so an older image's migration Job fails the release instead
    /// of restamping the schema.
    /// </summary>
    public static async Task MigrateJobStorageAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var target = services.GetRequiredService<JobStorageTarget>();
        var settings = services.GetRequiredService<IOptions<JobsOptions>>().Value.Storage;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(JobStorageSchema));

        await using var connection = new OracleConnection(target.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var before = OracleSchemaManager.GetSchemaVersion(connection, target.TablePrefix, target.SchemaName);
        var timeoutSeconds = (int)Math.Ceiling(settings.MigrationTimeout.TotalSeconds);
        await Task.Run(() => OracleSchemaManager.EnsureSchemaCreated(connection, target.TablePrefix, target.SchemaName, timeoutSeconds), cancellationToken);
        var after = OracleSchemaManager.GetSchemaVersion(connection, target.TablePrefix, target.SchemaName);
        Migrated(logger, target.TablePrefix, target.SchemaName, before, after);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Job storage {Prefix} objects in {Schema} migrated from schema version {Before} to {After}")]
    private static partial void Migrated(ILogger logger, string prefix, string schema, int before, int after);
}

/// <summary>
/// Readiness (<c>jobs-storage</c>): the pod reaches its schema and the <c>HF_</c> objects are at the version this build
/// needs. Without them the provider would start and fail at every poll (ORA-00942); after an upgrade the pod stays out
/// of service until <c>--migrate</c> has run.
/// </summary>
internal sealed class JobStorageReadinessCheck(JobStorageTarget target, IOptions<JobsOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var timeout = options.Value.Storage.ReadinessTimeout;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cancel.CancelAfter(timeout);
        try
        {
            await using var connection = new OracleConnection(target.ConnectionString);
            await connection.OpenAsync(cancel.Token);
            var version = await Task.Run(() => OracleSchemaManager.GetSchemaVersion(connection, target.TablePrefix, target.SchemaName), cancel.Token);
            if (version > OracleSchemaManager.CurrentSchemaVersion)
            {
                // A newer build migrated this schema: --migrate of this build refuses it, so do not suggest it.
                return HealthCheckResult.Unhealthy(
                    $"The {target.TablePrefix} job storage in {target.SchemaName} is at schema version {version}, newer than "
                    + $"this build supports ({OracleSchemaManager.CurrentSchemaVersion}). Deploy a build that supports it.");
            }

            return version == OracleSchemaManager.CurrentSchemaVersion
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy(
                    $"The {target.TablePrefix} job storage in {target.SchemaName} is at schema version {version}; this build needs "
                    + $"{OracleSchemaManager.CurrentSchemaVersion}. Run the worker with --migrate.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"No answer from the job storage within {timeout.TotalSeconds:0.#} s.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Cannot reach the job storage.", exception);
        }
    }
}
