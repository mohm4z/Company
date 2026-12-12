using System.Data.Common;
using System.Globalization;
using BB.Infrastructure.Persistence;
using Hangfire.Oracle.Core;
using Microsoft.Extensions.Configuration;

namespace BB.Jobs.Hosting;

/// <summary>
/// Where the worker's Hangfire objects are: the service's connection string with the storage's own pool settings
/// (always set explicitly: the provider would otherwise add <c>Min Pool Size</c> 5 and <c>Max Pool Size</c> 100), the
/// schema and the prefix (<c>HF_</c>).
/// </summary>
internal sealed record JobStorageTarget(string ConnectionString, string SchemaName, string TablePrefix)
{
    private const string UserIdKey = "User Id";

    public static JobStorageTarget Create(IConfiguration configuration, string serviceName, JobStorageSettings settings)
    {
        var name = settings.ConnectionStringName ?? PlatformJobs.DefaultConnectionStringName(serviceName);
        var connectionString = configuration.GetConnectionString(name);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{name}' is not configured (the job storage uses the service's own; set {JobsOptions.SectionName}:Storage:{nameof(JobStorageSettings.ConnectionStringName)} to use another).");
        }

        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        builder["Min Pool Size"] = settings.MinPoolSize.ToString(CultureInfo.InvariantCulture);
        builder["Max Pool Size"] = settings.MaxPoolSize.ToString(CultureInfo.InvariantCulture);
        builder["Connection Lifetime"] = ((int)Math.Ceiling(settings.ConnectionLifetime.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        if (!builder.ContainsKey("Connection Timeout"))
        {
            builder["Connection Timeout"] = ((int)Math.Ceiling(configuration.GetDatabaseOptions().ConnectionTimeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        var schema = settings.SchemaName;
        if (string.IsNullOrWhiteSpace(schema))
        {
            schema = builder.TryGetValue(UserIdKey, out var user) ? Convert.ToString(user, CultureInfo.InvariantCulture) : null;
        }

        if (string.IsNullOrWhiteSpace(schema))
        {
            throw new InvalidOperationException(
                $"Set {JobsOptions.SectionName}:Storage:{nameof(JobStorageSettings.SchemaName)}: connection string '{name}' names no User Id.");
        }

        return new JobStorageTarget(builder.ConnectionString, schema.Trim().ToUpperInvariant(), settings.TablePrefix);
    }

    /// <summary>The provider's options with the §4 values; validated by <see cref="OracleStorageOptions.Validate"/>.</summary>
    public static OracleStorageOptions StorageOptions(JobStorageSettings settings, string? schemaName, string tablePrefix)
    {
        var options = new OracleStorageOptions
        {
            SchemaName = schemaName,
            TablePrefix = tablePrefix,
            // The objects come from --migrate (OracleSchemaManager), never from a running pod.
            PrepareSchemaIfNecessary = false,
            InvisibilityTimeout = settings.InvisibilityTimeout,
            SlidingInvisibilityTimeout = settings.SlidingInvisibilityTimeout,
            DistributedLockTimeout = settings.DistributedLockTimeout,
            QueuePollInterval = settings.QueuePollInterval,
            CommandTimeout = (int)Math.Ceiling(settings.CommandTimeout.TotalSeconds),
        };
        options.Validate();
        return options;
    }

    public OracleStorageOptions StorageOptions(JobStorageSettings settings) => StorageOptions(settings, SchemaName, TablePrefix);
}
