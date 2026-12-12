using System.Security.Cryptography;
using BB.Jobs.OracleStorage.Tests.Host;
using Dapper;
using Hangfire.Oracle.Core;
using Hangfire.Oracle.Core.Schema;
using Oracle.ManagedDataAccess.Client;

namespace BB.Jobs.OracleStorage.Tests.Support;

using OracleStorage = Hangfire.Oracle.Core.OracleStorage;

/// <summary>
/// The scratch Oracle users the tests run against. Every test works on its own random table prefix
/// (<c>T{5 chars}_</c>) in the user's schema and drops it afterwards, so runs never see each other's rows.
/// </summary>
public static class OracleTestDatabase
{
    /// <summary>The main scratch user (the dev SALES user in this repo).</summary>
    public const string Variable = Program.ConnectionVariable;

    /// <summary>A second, different user for the schema-isolation test (the dev INVENTORY user).</summary>
    public const string SecondVariable = "COMPANY_ORACLE_TEST_CONNECTION_2";

    public static string ConnectionString => Environment.GetEnvironmentVariable(Variable)
        ?? throw new InvalidOperationException($"{Variable} is not set.");

    public static string SecondConnectionString => Environment.GetEnvironmentVariable(SecondVariable)
        ?? throw new InvalidOperationException($"{SecondVariable} is not set.");

    static OracleTestDatabase()
    {
        HostConfiguration.ConfigureSerializer();
    }

    /// <summary>Makes sure the serializer settings are applied before a test touches Hangfire.</summary>
    public static void EnsureConfigured()
    {
        HostConfiguration.ConfigureSerializer();
    }

    public static string NewPrefix()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        Span<char> chars = stackalloc char[5];
        for (var index = 0; index < chars.Length; index++)
        {
            chars[index] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        }

        return $"T{new string(chars)}_";
    }

    public static OracleStorageOptions FastOptions(string prefix) => HostConfiguration.ShortTimeouts(prefix);

    public static OracleStorage CreateStorage(string prefix, Action<OracleStorageOptions>? configure = null, string? connectionString = null)
    {
        EnsureConfigured();
        var options = FastOptions(prefix);
        configure?.Invoke(options);
        return new OracleStorage(connectionString ?? ConnectionString, options);
    }

    public static OracleConnection Open(string? connectionString = null)
    {
        var connection = new OracleConnection(connectionString ?? ConnectionString);
        connection.Open();
        return connection;
    }

    public static void Drop(string prefix, string? connectionString = null)
    {
        using var connection = Open(connectionString);
        OracleSchemaManager.DropSchema(connection, prefix);
    }

    /// <summary>Number of rows of a Hangfire table under a prefix.</summary>
    public static long Count(string prefix, string table, string? where = null, object? param = null, string? connectionString = null)
    {
        using var connection = Open(connectionString);
        return connection.ExecuteScalar<long>(
            $"SELECT COUNT(*) FROM {prefix}{table}" + (where == null ? string.Empty : " WHERE " + where),
            param);
    }

    /// <summary>The user's objects whose names contain the prefix (tables, sequences and PK_/IX_/UX_ indexes).</summary>
    public static IReadOnlyList<string> Objects(string prefix, string? connectionString = null)
    {
        using var connection = Open(connectionString);
        return connection.Query<string>(
            "SELECT OBJECT_TYPE || ' ' || OBJECT_NAME FROM USER_OBJECTS WHERE OBJECT_NAME LIKE :pPattern ESCAPE '\\' ORDER BY 1",
            new { pPattern = "%" + prefix.Replace("_", "\\_", StringComparison.Ordinal) + "%" }).ToList();
    }
}

/// <summary>A <see cref="FactAttribute"/> that runs only when <c>COMPANY_ORACLE_TEST_CONNECTION</c> names a scratch Oracle user.</summary>
public sealed class OracleFactAttribute : FactAttribute
{
    public OracleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleTestDatabase.Variable)))
        {
            Skip = $"Set {OracleTestDatabase.Variable} to an Oracle connection string to run the Oracle storage tests.";
        }
    }
}

/// <summary>Runs only when both scratch users are configured (schema isolation).</summary>
public sealed class TwoSchemaOracleFactAttribute : FactAttribute
{
    public TwoSchemaOracleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleTestDatabase.Variable))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleTestDatabase.SecondVariable)))
        {
            Skip = $"Set {OracleTestDatabase.Variable} and {OracleTestDatabase.SecondVariable} to two different Oracle users.";
        }
    }
}

/// <summary>One storage on its own prefix, shared by the tests of a class; dropped afterwards.</summary>
public sealed class StorageFixture : IDisposable
{
    public StorageFixture()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OracleTestDatabase.Variable)))
        {
            return;
        }

        Prefix = OracleTestDatabase.NewPrefix();
        Storage = OracleTestDatabase.CreateStorage(Prefix);
    }

    public string Prefix { get; } = "TSKIP_";

    public OracleStorage Storage { get; } = null!;

    public void Dispose()
    {
        if (Storage == null)
        {
            return;
        }

        Storage.Dispose();
        OracleTestDatabase.Drop(Prefix);
    }
}

/// <summary>A storage on a fresh prefix for one test, dropped on dispose.</summary>
public sealed class ScratchStorage : IDisposable
{
    private readonly List<OracleStorage> _extra = new();

    public ScratchStorage(Action<OracleStorageOptions>? configure = null)
    {
        Prefix = OracleTestDatabase.NewPrefix();
        Configure = configure;
        Storage = OracleTestDatabase.CreateStorage(Prefix, configure);
    }

    public string Prefix { get; }

    public Action<OracleStorageOptions>? Configure { get; }

    public OracleStorage Storage { get; }

    /// <summary>Another storage instance on the same prefix (another "pod").</summary>
    public OracleStorage Another(Action<OracleStorageOptions>? configure = null)
    {
        var storage = OracleTestDatabase.CreateStorage(Prefix, configure ?? Configure);
        _extra.Add(storage);
        return storage;
    }

    public void Dispose()
    {
        foreach (var storage in _extra)
        {
            storage.Dispose();
        }

        Storage.Dispose();
        OracleTestDatabase.Drop(Prefix);
    }
}
