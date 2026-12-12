using System.Security.Cryptography;
using BB.Infrastructure.Idempotency;
using BB.Infrastructure.Jobs;
using BB.Jobs.History;
using BB.Messaging.Outbox;
using Hangfire.Oracle.Core.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Oracle.ManagedDataAccess.Client;

namespace BB.Jobs.Tests.Support;

/// <summary>
/// The scratch Oracle user of the integration tests (<c>COMPANY_ORACLE_TEST_CONNECTION</c>, the dev SALES user in this
/// repo). Every test works on its own random prefix <c>J{5 chars}_</c>: the Hangfire objects (<c>J…_JOB</c>, ...) and
/// the BB.Jobs tables (<c>J…_JOB_RUNS</c>, ...) carry it, and the test drops them afterwards. Nothing touches
/// <c>HF_</c> or the service's own JOB_* tables.
/// </summary>
public static class OracleJobsDatabase
{
    public const string Variable = "COMPANY_ORACLE_TEST_CONNECTION";

    public static string ConnectionString => Environment.GetEnvironmentVariable(Variable)
        ?? throw new InvalidOperationException($"{Variable} is not set.");

    public static bool Configured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable));

    public static string NewPrefix()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        Span<char> chars = stackalloc char[5];
        for (var index = 0; index < chars.Length; index++)
        {
            chars[index] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return $"J{new string(chars)}_";
    }

    public static OracleConnection Open()
    {
        var connection = new OracleConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Drops the prefix's Hangfire objects and BB.Jobs tables (whatever exists).</summary>
    public static void Drop(string prefix)
    {
        using var connection = Open();
        OracleSchemaManager.DropSchema(connection, prefix);
        foreach (var table in TestJobsDbContext.Tables)
        {
            using var command = connection.CreateCommand();
            // Constant test table names, not input.
            command.CommandText = $"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {prefix}{table} PURGE'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
            command.ExecuteNonQuery();
        }
    }

    /// <summary>The user's objects whose names contain the prefix.</summary>
    public static IReadOnlyList<string> Objects(string prefix)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT OBJECT_NAME FROM USER_OBJECTS WHERE OBJECT_NAME LIKE :pPattern ESCAPE '\\'";
        command.Parameters.Add(new OracleParameter("pPattern", "%" + prefix.Replace("_", "\\_", StringComparison.Ordinal) + "%"));
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}

/// <summary>Runs only when <c>COMPANY_ORACLE_TEST_CONNECTION</c> names a scratch Oracle user.</summary>
public sealed class OracleFactAttribute : FactAttribute
{
    public OracleFactAttribute()
    {
        if (!OracleJobsDatabase.Configured)
        {
            Skip = $"Set {OracleJobsDatabase.Variable} to an Oracle connection string to run the BB.Jobs Oracle tests.";
        }
    }
}

/// <summary>The table prefix of one test, for the DbContext's model.</summary>
public sealed record TestTablePrefix(string Value);

/// <summary>
/// A service DbContext as a worker's would be: JOB_RUNS, JOB_RUN_EVENTS, JOB_SCHEDULES (<c>ApplyJobHistory</c>),
/// JOB_LOCK seeded with the lock names, OUTBOX_MESSAGES and IDEMPOTENCY_KEYS, every table, key and index renamed with
/// the test's prefix.
/// </summary>
public sealed class TestJobsDbContext(DbContextOptions<TestJobsDbContext> options, TestTablePrefix prefix, TestLockNames lockNames) : DbContext(options)
{
    public static readonly string[] Tables =
    [
        JobRunConfiguration.TableName, JobRunEventConfiguration.TableName, JobScheduleConfiguration.TableName, Management.JobSubmissionConfiguration.TableName,
        JobLockConfiguration.TableName,
        OutboxTable, IdempotencyRecordConfiguration.TableName,
    ];

    /// <summary>The outbox (audit entries of the management API go there, as in a service).</summary>
    public const string OutboxTable = "OUTBOX_MESSAGES";

    public string Prefix { get; } = prefix.Value;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyJobHistory();
        modelBuilder.ApplyConfiguration(new JobLockConfiguration(lockNames.Names));
        // What a service's context also has, for the management API: the outbox (audit) and Idempotency-Key requests.
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            entity.SetTableName(Prefix + entity.GetTableName());
            foreach (var key in entity.GetKeys())
            {
                key.SetName(Prefix + key.GetName());
            }

            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName(Prefix + index.GetDatabaseName());
            }
        }
    }

    /// <summary>One model per prefix (EF caches models by DbContext type otherwise).</summary>
    public sealed class ModelCacheKeys : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), (context as TestJobsDbContext)?.Prefix, designTime);
    }
}

/// <summary>The JOB_LOCK rows of the test worker.</summary>
public sealed record TestLockNames(string[] Names);
