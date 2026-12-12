using Hangfire.Logging;
using Hangfire.Oracle.Core.BackgroundProcesses;
using Hangfire.Oracle.Core.Queue;
using Hangfire.Oracle.Core.Schema;
using Hangfire.Server;
using Hangfire.Storage;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Oracle storage implementation for Hangfire.
/// Provides job storage, queue management, and monitoring capabilities using Oracle database.
/// </summary>
/// <remarks>
/// <para>
/// This implementation is optimized for Oracle Database 19c and higher.
/// Key features include:
/// </para>
/// <list type="bullet">
///   <item><description>Non-blocking job queue with <c>FOR UPDATE SKIP LOCKED</c></description></item>
///   <item><description>Lease-based distributed locks on the database clock, reentrant per connection</description></item>
///   <item><description>The Hangfire 1.8 storage features (see <see cref="HasFeature"/>)</description></item>
///   <item><description>Background processes for counter aggregation and cleanup</description></item>
/// </list>
/// <para>
/// Fork changes (see README.md): every table is qualified with the schema instead of changing the pooled session's
/// <c>CURRENT_SCHEMA</c>; Hangfire 1.8 feature flags; storage-wide background processes.
/// </para>
/// </remarks>
public class OracleStorage : JobStorage, IDisposable
{
    private static readonly ILog _logger = LogProvider.GetLogger(typeof(OracleStorage));

    private readonly string _connectionString;
    private readonly OracleStorageOptions _options;
    private readonly Lazy<JobQueueProviderCollection> _queueProviders;
    private readonly SemaphoreSlim _connectionSemaphore;
    private readonly Dictionary<string, bool> _features;
    private string? _displayName;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance with the specified connection string using default options.
    /// </summary>
    /// <param name="connectionString">Oracle database connection string.</param>
    /// <exception cref="ArgumentNullException">When connection string is null or empty.</exception>
    public OracleStorage(string connectionString)
        : this(connectionString, new OracleStorageOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance with the specified connection string and options.
    /// </summary>
    /// <param name="connectionString">Oracle database connection string.</param>
    /// <param name="options">Storage configuration options.</param>
    /// <exception cref="ArgumentNullException">When connection string or options is null.</exception>
    public OracleStorage(string connectionString, OracleStorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentNullException(nameof(connectionString));
        }

        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _connectionString = EnhanceConnectionString(connectionString, _options);

        // Limit concurrent connection creation during bursts
        _connectionSemaphore = new SemaphoreSlim(50, 50);

        _queueProviders = new Lazy<JobQueueProviderCollection>(
            () => new JobQueueProviderCollection(new OracleJobQueueProvider(this, _options)));

        _features = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            { JobStorageFeatures.ExtendedApi, true },
            { JobStorageFeatures.JobQueueProperty, true },
            { JobStorageFeatures.ProcessesInsteadOfComponents, true },
            { JobStorageFeatures.Connection.BatchedGetFirstByLowest, true },
            { JobStorageFeatures.Connection.GetUtcDateTime, true },
            { JobStorageFeatures.Connection.GetSetContains, true },
            { JobStorageFeatures.Connection.LimitedGetSetCount, true },
            { JobStorageFeatures.Transaction.AcquireDistributedLock, true },
            { JobStorageFeatures.Transaction.CreateJob, true },
            { JobStorageFeatures.Transaction.SetJobParameter, true },
            { JobStorageFeatures.Transaction.RemoveFromQueue(typeof(FetchedJobContext)), true },
            { JobStorageFeatures.Monitoring.DeletedStateGraphs, true },
            { JobStorageFeatures.Monitoring.AwaitingJobs, true }
        };

        if (_options.PrepareSchemaIfNecessary)
        {
            InitializeSchema();
        }

        _logger.InfoFormat(
            "Hangfire Oracle storage initialized. Target: Oracle {0}+, Schema: {1}",
            (int)_options.MinimumDatabaseVersion,
            _options.SchemaName ?? "(default)");
    }

    /// <summary>
    /// Gets the storage configuration options.
    /// </summary>
    public OracleStorageOptions Options => _options;

    /// <summary>
    /// Gets the database connection string.
    /// </summary>
    public string ConnectionString => _connectionString;

    /// <summary>
    /// Gets the collection of queue providers.
    /// </summary>
    public JobQueueProviderCollection QueueProviders => _queueProviders.Value;

    /// <summary>
    /// Reads are linearizable: a committed write is visible to every later read on any connection (Oracle read
    /// committed on one database). Lets Hangfire's state changer skip its retry loop for missing job data.
    /// </summary>
    public override bool LinearizableReads => true;

    /// <summary>
    /// Creates a new storage connection for job operations.
    /// </summary>
    public override IStorageConnection GetConnection()
    {
        return new OracleStorageConnection(this);
    }

    /// <summary>
    /// Creates a new monitoring API instance for dashboard support.
    /// </summary>
    public override IMonitoringApi GetMonitoringApi()
    {
        return new OracleMonitoringApi(this);
    }

    /// <summary>
    /// The Hangfire 1.8 storage features this storage supports.
    /// </summary>
    public override bool HasFeature(string featureId)
    {
        ArgumentNullException.ThrowIfNull(featureId);
        return _features.TryGetValue(featureId, out var supported) ? supported : base.HasFeature(featureId);
    }

    /// <summary>
    /// Gets the background server components for maintenance operations (Hangfire before 1.8 only; 1.8 uses
    /// <see cref="GetStorageWideProcesses"/> because <see cref="JobStorageFeatures.ProcessesInsteadOfComponents"/> is on).
    /// </summary>
#pragma warning disable CS0618 // IServerComponent is obsolete but required for Hangfire
    [Obsolete("Use GetStorageWideProcesses.")]
    public override IEnumerable<IServerComponent> GetComponents()
#pragma warning restore CS0618
    {
        yield return new CounterAggregationProcess(this, _options.CounterAggregationInterval, _options.CleanupBatchSize);
        yield return new ExpiredRecordsCleanupProcess(this, _options.JobExpirationCheckInterval, _options.CleanupBatchSize);
    }

    /// <summary>
    /// The counter aggregator and the expiration manager, run by every Hangfire server on this storage.
    /// </summary>
    public override IEnumerable<IBackgroundProcess> GetStorageWideProcesses()
    {
        yield return new CounterAggregationProcess(this, _options.CounterAggregationInterval, _options.CleanupBatchSize);
        yield return new ExpiredRecordsCleanupProcess(this, _options.JobExpirationCheckInterval, _options.CleanupBatchSize);
    }

    /// <summary>
    /// Writes storage configuration to the log.
    /// </summary>
    public override void WriteOptionsToLog(ILog logger)
    {
        logger.Info("Using Oracle storage for Hangfire with the following options:");
        logger.InfoFormat("    Minimum Oracle Version: {0}", _options.MinimumDatabaseVersion);
        logger.InfoFormat("    Schema: {0}", _options.SchemaName ?? "(default)");
        logger.InfoFormat("    Table prefix: {0}", _options.TablePrefix);
        logger.InfoFormat("    Queue poll interval: {0}", _options.QueuePollInterval);
        logger.InfoFormat("    Invisibility timeout: {0}", _options.InvisibilityTimeout);
        logger.InfoFormat("    Sliding invisibility timeout: {0}", _options.SlidingInvisibilityTimeout);
        logger.InfoFormat("    Distributed lock lease: {0}", _options.DistributedLockTimeout);
        logger.InfoFormat("    Job expiration check: {0}", _options.JobExpirationCheckInterval);
        logger.InfoFormat("    Counter aggregation: {0}", _options.CounterAggregationInterval);
        logger.InfoFormat("    Use SKIP LOCKED: {0}", _options.UseSkipLocked);
        logger.InfoFormat("    Command timeout: {0}s", _options.CommandTimeout);
        logger.InfoFormat("    Max retry attempts: {0}", _options.MaxRetryAttempts);
    }

    /// <summary>
    /// Returns a display name for this storage instance.
    /// </summary>
    public override string ToString()
    {
        if (_displayName != null)
        {
            return _displayName;
        }

        _displayName = BuildDisplayName();
        return _displayName;
    }

    /// <summary>
    /// Creates and opens a new Oracle database connection (from the ODP.NET pool).
    /// </summary>
    /// <remarks>
    /// Upstream ran <c>ALTER SESSION SET CURRENT_SCHEMA</c> on every open, which changed the pooled session for
    /// whoever used it next. Every statement here qualifies its tables with the schema, so the session is left as is.
    /// </remarks>
    internal OracleConnection CreateAndOpenConnection()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Brief wait to prevent connection storms
        if (!_connectionSemaphore.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("Timeout waiting for connection slot.");
        }

        try
        {
            var connection = new OracleConnection(_connectionString);
            try
            {
                connection.Open();
            }
            catch
            {
                connection.Dispose();
                throw;
            }

            return connection;
        }
        finally
        {
            _connectionSemaphore.Release();
        }
    }

    /// <summary>
    /// Gets the fully qualified table name with optional schema and prefix.
    /// </summary>
    internal string GetTableName(string tableName)
    {
        var prefix = OracleIdentifier.ValidatePrefix(_options.TablePrefix, nameof(_options.TablePrefix));
        var objectName = OracleIdentifier.Validate(tableName, nameof(tableName));
        var fullTableName = $"{prefix}{objectName}";

        _ = OracleIdentifier.Validate(fullTableName, nameof(tableName));

        if (!string.IsNullOrWhiteSpace(_options.SchemaName))
        {
            return $"{OracleIdentifier.Validate(_options.SchemaName, nameof(_options.SchemaName))}.{fullTableName}";
        }

        return fullTableName;
    }

    /// <summary>
    /// The command timeout of statements inside a write transaction.
    /// </summary>
    internal int TransactionCommandTimeout
    {
        get
        {
            var transactionSeconds = (int)Math.Min(
                int.MaxValue,
                Math.Max(1, Math.Ceiling(_options.TransactionTimeout.TotalSeconds)));
            return _options.CommandTimeout == 0
                ? transactionSeconds
                : Math.Min(_options.CommandTimeout, transactionSeconds);
        }
    }

    /// <summary>The application's UTC time, used where Hangfire itself uses <c>DateTime.UtcNow</c>.</summary>
    internal static DateTime UtcNow() => DateTime.UtcNow;

    /// <summary>
    /// Releases resources used by the storage.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases resources used by the storage.
    /// </summary>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (disposing)
        {
            _connectionSemaphore.Dispose();
        }
    }

    private void InitializeSchema()
    {
        using var connection = CreateAndOpenConnection();
        OracleSchemaManager.EnsureSchemaCreated(
            connection,
            _options.TablePrefix,
            _options.SchemaName,
            _options.CommandTimeout);
    }

    private string BuildDisplayName()
    {
        try
        {
            // Extract meaningful info from connection string for display
            var builder = new OracleConnectionStringBuilder(_connectionString);
            var dataSource = builder.DataSource;

            return string.IsNullOrEmpty(dataSource)
                ? "Hangfire.Oracle.Core"
                : $"Hangfire.Oracle.Core: {dataSource}";
        }
        catch (ArgumentException)
        {
            return "Hangfire.Oracle.Core";
        }
    }

    /// <summary>
    /// Enhances the connection string with ODP.NET best practice settings.
    /// </summary>
    private static string EnhanceConnectionString(string connectionString, OracleStorageOptions options)
    {
        try
        {
            var builder = new OracleConnectionStringBuilder(connectionString);

            // Only set defaults if not already specified
            // Connection pooling optimization for Hangfire's usage pattern
            if (!builder.TryGetValue("Min Pool Size", out _))
            {
                builder.MinPoolSize = 5;
            }

            if (!builder.TryGetValue("Max Pool Size", out _))
            {
                builder.MaxPoolSize = 100;
            }

            if (!builder.TryGetValue("Connection Lifetime", out _))
            {
                builder.ConnectionLifeTime = 120;
            }

            if (!builder.TryGetValue("Connection Timeout", out _) && options.CommandTimeout > 0)
            {
                builder.ConnectionTimeout = options.CommandTimeout;
            }

            // Enable self-tuning for Oracle 19c+
            if (!builder.TryGetValue("Self Tuning", out _))
            {
                builder["Self Tuning"] = true;
            }

            // Set statement cache size for better prepared statement reuse
            if (options.EnableStatementCaching && !builder.TryGetValue("Statement Cache Size", out _))
            {
                builder["Statement Cache Size"] = options.StatementCacheSize;
            }

            return builder.ConnectionString;
        }
        catch (ArgumentException ex)
        {
            _logger.WarnFormat("Could not enhance connection string: {0}", ex.Message);
            return connectionString;
        }
    }
}
