using System.Security.Cryptography;
using System.Text;
using Dapper;
using Hangfire.Logging;
using Hangfire.Oracle.Core.Exceptions;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// An owner-aware distributed lock: one row per resource in <c>DISTRIBUTED_LOCK</c> with a lease that the holder
/// renews every third of <see cref="OracleStorageOptions.DistributedLockTimeout"/>. A lock whose holder died is free
/// once its lease expired.
/// </summary>
/// <remarks>
/// Fork changes (see README.md): the lease is computed on the database clock (clock skew between pods can no longer
/// steal a live lock); each operation uses a pooled connection instead of holding one for the lock's lifetime (the
/// renewal timer and <see cref="Dispose"/> no longer race on one connection); a timeout throws Hangfire's
/// <see cref="Storage.DistributedLockTimeoutException"/> (Hangfire's schedulers expect it) while other database errors
/// propagate unchanged; resource names longer than 255 characters are shortened with a hash; DBMS_LOCK mode removed.
/// Reentrancy is provided by <see cref="OracleStorageConnection.AcquireDistributedLock"/>.
/// </remarks>
public sealed class OracleDistributedLock : IDisposable
{
    /// <summary>Width of <c>DISTRIBUTED_LOCK.RESOURCE_NAME</c> (schema version 3).</summary>
    internal const int MaxResourceLength = 255;

    private static readonly ILog _logger = LogProvider.GetLogger(typeof(OracleDistributedLock));
    private readonly OracleStorage _storage;
    private readonly string _resource;
    private readonly string _storedResource;
    private readonly string _ownerId = Guid.NewGuid().ToString("N");
    private readonly Timer _leaseTimer;
    private readonly object _sync = new();
    private bool _disposed;
    private bool _leaseLostReported;

    /// <summary>Gets the protected resource name.</summary>
    public string Resource => _resource;

    /// <summary>Gets when this owner acquired the lock (UTC).</summary>
    public DateTime AcquiredAt { get; }

    /// <summary>Acquires a distributed lock for the supplied resource, waiting up to <paramref name="timeout"/>.</summary>
    /// <exception cref="DistributedLockAcquisitionException">The lock is still held by another owner after the timeout.</exception>
    public OracleDistributedLock(OracleStorage storage, string resource, TimeSpan timeout)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        if (string.IsNullOrWhiteSpace(resource))
        {
            throw new ArgumentException("Resource names cannot be empty.", nameof(resource));
        }

        if (timeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        _resource = resource;
        _storedResource = NormalizeResource(resource);

        AcquireTableLock(timeout);
        AcquiredAt = DateTime.UtcNow;

        var renewalInterval = TimeSpan.FromTicks(
            Math.Max(TimeSpan.FromSeconds(1).Ticks, _storage.Options.DistributedLockTimeout.Ticks / 3));
        _leaseTimer = new Timer(RenewLease, null, renewalInterval, renewalInterval);
    }

    private double LeaseSeconds => _storage.Options.DistributedLockTimeout.TotalSeconds;

    /// <summary>Renews this owner's lease. Returns false when the lock is no longer held by this owner.</summary>
    public bool Extend()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return ExtendCore();
        }
    }

    /// <summary>Releases the lock only when it is still owned by this instance.</summary>
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            // Set under the lock: a renewal already running finishes first, none starts afterwards.
            _disposed = true;
        }

        _leaseTimer.Dispose();

        try
        {
            using var connection = _storage.CreateAndOpenConnection();
            connection.Execute(
                $@"DELETE FROM {_storage.GetTableName("DISTRIBUTED_LOCK")}
                   WHERE RESOURCE_NAME = :pResource AND OWNER_ID = :pOwner",
                new { pResource = _storedResource, pOwner = _ownerId },
                commandTimeout: _storage.Options.CommandTimeout);
        }
        catch (Exception ex) when (ex is OracleException or TimeoutException or InvalidOperationException)
        {
            // The lease expires on its own; nothing else to do.
            _logger.WarnException($"Could not release distributed lock '{_resource}'; it frees when its lease expires.", ex);
        }
    }

    /// <summary>
    /// The value stored in <c>RESOURCE_NAME</c>: the resource itself, or (when longer than 255 characters) its first
    /// 190 characters, a colon and the SHA-256 of the whole name in hex.
    /// </summary>
    internal static string NormalizeResource(string resource)
    {
        if (resource.Length <= MaxResourceLength)
        {
            return resource;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(resource)));
        return string.Concat(resource.AsSpan(0, MaxResourceLength - hash.Length - 1), ":", hash);
    }

    private bool ExtendCore()
    {
        using var connection = _storage.CreateAndOpenConnection();
        return connection.Execute(
            $@"UPDATE {_storage.GetTableName("DISTRIBUTED_LOCK")}
               SET EXPIRE_AT = {OracleSql.UtcNow} + {OracleSql.Seconds("pLease")}
               WHERE RESOURCE_NAME = :pResource AND OWNER_ID = :pOwner",
            new { pResource = _storedResource, pOwner = _ownerId, pLease = LeaseSeconds },
            commandTimeout: _storage.Options.CommandTimeout) == 1;
    }

    private void AcquireTableLock(TimeSpan timeout)
    {
        var started = DateTime.UtcNow;
        var attempt = 0;

        while (true)
        {
            attempt++;

            try
            {
                using var connection = _storage.CreateAndOpenConnection();
                var affected = connection.Execute(
                    $@"MERGE INTO {_storage.GetTableName("DISTRIBUTED_LOCK")} target
                       USING (SELECT :pResource RESOURCE_NAME FROM DUAL) source
                       ON (target.RESOURCE_NAME = source.RESOURCE_NAME)
                       WHEN MATCHED THEN UPDATE SET
                         target.OWNER_ID = :pOwner,
                         target.CREATED_AT = {OracleSql.UtcNow},
                         target.EXPIRE_AT = {OracleSql.UtcNow} + {OracleSql.Seconds("pLease")}
                         WHERE target.EXPIRE_AT <= {OracleSql.UtcNow}
                       WHEN NOT MATCHED THEN INSERT (RESOURCE_NAME, OWNER_ID, CREATED_AT, EXPIRE_AT)
                         VALUES (:pResource, :pOwner, {OracleSql.UtcNow}, {OracleSql.UtcNow} + {OracleSql.Seconds("pLease")})",
                    new { pResource = _storedResource, pOwner = _ownerId, pLease = LeaseSeconds },
                    commandTimeout: _storage.Options.CommandTimeout);

                if (affected == 1)
                {
                    return;
                }
            }
            catch (OracleException ex) when (
                OracleErrorCodes.IsUniqueConstraintViolation(ex)
                || OracleErrorCodes.IsTransientError(ex.Number))
            {
                _logger.DebugFormat("Lock contention for '{0}' (ORA-{1}).", _resource, ex.Number);
            }

            var remaining = timeout - (DateTime.UtcNow - started);
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var delay = OracleErrorCodes.CalculateRetryDelay(
                Math.Min(attempt, 6),
                TimeSpan.FromMilliseconds(25),
                TimeSpan.FromSeconds(1));
            Thread.Sleep(remaining < delay ? remaining : delay);
        }

        throw new DistributedLockAcquisitionException(_resource, timeout);
    }

    private void RenewLease(object? state)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (!ExtendCore() && !_leaseLostReported)
                {
                    _leaseLostReported = true;
                    _logger.WarnFormat("Distributed lock '{0}' is no longer owned by this instance (its lease expired).", _resource);
                }
            }
            catch (Exception ex) when (ex is OracleException or TimeoutException or InvalidOperationException)
            {
                _logger.WarnException($"Could not renew distributed lock '{_resource}'.", ex);
            }
        }
    }
}
