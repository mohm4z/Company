using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Fork extension: what a command queued with <see cref="OracleWriteOnlyTransaction.AddCommand"/> gets while the commit
/// runs. Everything it writes through <see cref="Connection"/> in <see cref="Transaction"/> commits or rolls back with
/// Hangfire's own writes of the same commit.
/// </summary>
public sealed class OracleCommitContext
{
    private readonly OracleWriteOnlyTransaction _owner;

    internal OracleCommitContext(OracleWriteOnlyTransaction owner, OracleConnection connection, OracleTransaction transaction)
    {
        _owner = owner;
        Connection = connection;
        Transaction = transaction;
    }

    /// <summary>The commit's connection (open).</summary>
    public OracleConnection Connection { get; }

    /// <summary>The commit's database transaction.</summary>
    public OracleTransaction Transaction { get; }

    /// <summary>Adds (or rescores) a set item now, in this commit: Hangfire's <c>AddToSet</c>, from inside a command.</summary>
    public void AddToSet(string key, string value, double score = 0.0) => _owner.AddToSetNow(Connection, Transaction, key, value, score);
}
