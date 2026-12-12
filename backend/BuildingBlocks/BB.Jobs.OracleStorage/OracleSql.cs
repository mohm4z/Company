using System.Data;
using System.Globalization;
using Dapper;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Small SQL helpers shared by the storage classes (fork addition, see README.md).
/// </summary>
internal static class OracleSql
{
    /// <summary>
    /// The database's current UTC time. Used for every lease (fetched jobs, distributed locks, server heartbeats)
    /// so that clock skew between pods can never make a live lease look expired.
    /// </summary>
    public const string UtcNow = "SYS_EXTRACT_UTC(SYSTIMESTAMP)";

    /// <summary>Largest state reason stored (<c>JOB_STATE.REASON</c> is NVARCHAR2(100)); Hangfire.SqlServer keeps 99.</summary>
    public const int MaxReasonLength = 99;

    /// <summary>An interval of <paramref name="bindName"/> seconds, for <c>UtcNow +/- interval</c>.</summary>
    public static string Seconds(string bindName) => $"NUMTODSINTERVAL(:{bindName}, 'SECOND')";

    /// <summary>A string bound as NCLOB: values longer than 4,000 bytes (or 2,000 Arabic characters) stay intact.</summary>
    public static NClobParameter NClob(string? value) => new(value);

    public static string? TruncateReason(string? reason)
    {
        return reason is null || reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
    }

    /// <summary>Oracle returns TIMESTAMP values with an unspecified kind; everything stored is UTC.</summary>
    public static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static DateTime? AsUtc(DateTime? value) => value.HasValue ? AsUtc(value.Value) : null;

    /// <summary>Converts a value Dapper returned for an Oracle NUMBER column.</summary>
    public static long ToInt64(object? value)
    {
        return value switch
        {
            null or DBNull => 0,
            long l => l,
            int i => i,
            decimal d => decimal.ToInt64(d),
            global::Oracle.ManagedDataAccess.Types.OracleDecimal od => od.IsNull ? 0 : decimal.ToInt64(od.Value),
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
        };
    }

    public static DateTime? ToNullableUtc(object? value)
    {
        return value switch
        {
            null or DBNull => null,
            DateTime d => AsUtc(d),
            _ => AsUtc(Convert.ToDateTime(value, CultureInfo.InvariantCulture))
        };
    }

    /// <summary>Hangfire job ids are numbers in this storage; anything else is "not found", never an exception.</summary>
    public static bool TryParseJobId(string? jobId, out long id)
    {
        return long.TryParse(jobId, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
    }

    public static long ParseJobId(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        if (!TryParseJobId(jobId, out var id))
        {
            throw new ArgumentException($"Job id '{jobId}' is not a number.", nameof(jobId));
        }

        return id;
    }

    /// <summary>
    /// Runs a MERGE (or other upsert) and repeats it once on ORA-00001. Two sessions merging the same new key both
    /// take the "insert" branch; the second waits for the first and then fails with ORA-00001. Oracle rolls back
    /// only that statement, so running it again (now the "update" branch) is safe inside a transaction too.
    /// </summary>
    public static int ExecuteUpsert(
        IDbConnection connection,
        string sql,
        object param,
        IDbTransaction? transaction,
        int commandTimeout)
    {
        try
        {
            return connection.Execute(sql, param, transaction, commandTimeout);
        }
        catch (OracleException ex) when (ex.Number == OracleErrorCodes.UniqueConstraintViolated)
        {
            return connection.Execute(sql, param, transaction, commandTimeout);
        }
    }

    /// <summary>A Dapper parameter bound as <see cref="OracleDbType.NClob"/>.</summary>
    internal sealed class NClobParameter : SqlMapper.ICustomQueryParameter
    {
        private readonly string? _value;

        public NClobParameter(string? value)
        {
            _value = value;
        }

        public void AddParameter(IDbCommand command, string name)
        {
            var parameter = new OracleParameter(name, OracleDbType.NClob)
            {
                Value = (object?)_value ?? DBNull.Value
            };
            command.Parameters.Add(parameter);
        }
    }
}
