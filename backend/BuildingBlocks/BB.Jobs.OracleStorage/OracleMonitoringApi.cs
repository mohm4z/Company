using System.Globalization;
using Dapper;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
using Oracle.ManagedDataAccess.Client;

namespace Hangfire.Oracle.Core;

/// <summary>
/// Oracle monitoring API implementation (the dashboard's data source).
/// </summary>
/// <remarks>
/// Fork changes (see README.md), all following Hangfire.SqlServer 1.8:
/// <list type="bullet">
/// <item>Derives from <see cref="JobStorageMonitor"/>; adds awaiting jobs and counts, deleted-job timelines and the
/// Awaiting / Retries statistics.</item>
/// <item>Timelines read the <c>stats:{type}:{date}</c> counters (upstream counted state rows, which disappear when
/// jobs expire, and its hourly keys never matched the rows).</item>
/// <item>Enqueued / fetched lists come from the queue monitor (only waiting or only fetched rows, in queue order);
/// EnqueuedAt is the time the job entered the Enqueued state.</item>
/// <item>Job lists order Processing, Scheduled and Awaiting oldest first and the rest newest first; the dates shown
/// are the time the current state was set; jobs that cannot be loaded are listed with their load exception.</item>
/// <item>Job details include the job parameters and history newest first, and do not throw for unknown types.</item>
/// <item>Counts are capped at <see cref="OracleStorageOptions.DashboardJobListLimit"/>; job ids that are not
/// numbers give no result instead of an exception.</item>
/// </list>
/// </remarks>
public class OracleMonitoringApi : JobStorageMonitor
{
    private readonly OracleStorage _storage;

    /// <summary>Creates the monitoring API for a storage.</summary>
    public OracleMonitoringApi(OracleStorage storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    private int CommandTimeout => _storage.Options.CommandTimeout;

    /// <inheritdoc/>
    public override StatisticsDto GetStatistics()
    {
        using var connection = _storage.CreateAndOpenConnection();

        var byState = connection.Query(
            $@"SELECT STATE_NAME, COUNT(*) AS CNT
               FROM {_storage.GetTableName("JOB")}
               WHERE STATE_NAME IN (:pEnqueued, :pFailed, :pProcessing, :pScheduled, :pAwaiting)
               GROUP BY STATE_NAME",
            new
            {
                pEnqueued = EnqueuedState.StateName,
                pFailed = FailedState.StateName,
                pProcessing = ProcessingState.StateName,
                pScheduled = ScheduledState.StateName,
                pAwaiting = AwaitingState.StateName
            },
            commandTimeout: CommandTimeout)
            .ToDictionary(x => (string)x.STATE_NAME, x => OracleSql.ToInt64(x.CNT), StringComparer.Ordinal);

        long CountOf(string state) => byState.TryGetValue(state, out var value) ? value : 0;

        var counters = connection.Query(
            $@"SELECT KEY_NAME, SUM(VALUE) AS TOTAL
               FROM (
                 SELECT KEY_NAME, VALUE FROM {_storage.GetTableName("COUNTER")} WHERE KEY_NAME IN (:pSucceeded, :pDeleted)
                 UNION ALL
                 SELECT KEY_NAME, VALUE FROM {_storage.GetTableName("AGGREGATED_COUNTER")} WHERE KEY_NAME IN (:pSucceeded, :pDeleted)
               )
               GROUP BY KEY_NAME",
            new { pSucceeded = "stats:succeeded", pDeleted = "stats:deleted" },
            commandTimeout: CommandTimeout)
            .ToDictionary(x => (string)x.KEY_NAME, x => OracleSql.ToInt64(x.TOTAL), StringComparer.Ordinal);

        var sets = connection.Query(
            $@"SELECT KEY_NAME, COUNT(*) AS CNT
               FROM {_storage.GetTableName("SET")}
               WHERE KEY_NAME IN (:pRecurring, :pRetries)
               GROUP BY KEY_NAME",
            new { pRecurring = "recurring-jobs", pRetries = "retries" },
            commandTimeout: CommandTimeout)
            .ToDictionary(x => (string)x.KEY_NAME, x => OracleSql.ToInt64(x.CNT), StringComparer.Ordinal);

        var servers = OracleSql.ToInt64(connection.ExecuteScalar(
            $"SELECT COUNT(*) FROM {_storage.GetTableName("SERVER")}",
            commandTimeout: CommandTimeout));

        return new StatisticsDto
        {
            Enqueued = CountOf(EnqueuedState.StateName),
            Failed = CountOf(FailedState.StateName),
            Processing = CountOf(ProcessingState.StateName),
            Scheduled = CountOf(ScheduledState.StateName),
            Awaiting = CountOf(AwaitingState.StateName),
            Servers = servers,
            Succeeded = counters.TryGetValue("stats:succeeded", out var succeeded) ? succeeded : 0,
            Deleted = counters.TryGetValue("stats:deleted", out var deleted) ? deleted : 0,
            Recurring = sets.TryGetValue("recurring-jobs", out var recurring) ? recurring : 0,
            Retries = sets.TryGetValue("retries", out var retries) ? retries : 0,
            Queues = _storage.QueueProviders.SelectMany(x => x.GetMonitor().GetAllQueues()).Distinct(StringComparer.Ordinal).LongCount()
        };
    }

    /// <inheritdoc/>
    public override IList<QueueWithTopEnqueuedJobsDto> Queues()
    {
        var tuples = _storage.QueueProviders
            .Select(x => x.GetMonitor())
            .SelectMany(x => x.GetAllQueues(), (monitor, queue) => new { Monitor = monitor, Queue = queue })
            .OrderBy(x => x.Queue, StringComparer.Ordinal)
            .ToArray();

        var result = new List<QueueWithTopEnqueuedJobsDto>(tuples.Length);
        foreach (var tuple in tuples)
        {
            var firstIds = tuple.Monitor.GetEnqueuedJobIds(tuple.Queue, 0, 5);
            var statistics = tuple.Monitor.GetStatistics(tuple.Queue);

            result.Add(new QueueWithTopEnqueuedJobsDto
            {
                Name = tuple.Queue,
                Length = statistics.EnqueuedCount,
                Fetched = statistics.FetchedCount,
                FirstJobs = EnqueuedJobsByIds(firstIds)
            });
        }

        return result;
    }

    /// <inheritdoc/>
    public override JobList<EnqueuedJobDto> EnqueuedJobs(string queue, int from, int perPage)
    {
        ArgumentNullException.ThrowIfNull(queue);
        (from, perPage) = NormalizePage(from, perPage);
        var ids = _storage.QueueProviders.GetProvider(queue).GetMonitor().GetEnqueuedJobIds(queue, from, perPage);
        return EnqueuedJobsByIds(ids);
    }

    /// <inheritdoc/>
    public override JobList<FetchedJobDto> FetchedJobs(string queue, int from, int perPage)
    {
        ArgumentNullException.ThrowIfNull(queue);
        (from, perPage) = NormalizePage(from, perPage);
        var ids = _storage.QueueProviders.GetProvider(queue).GetMonitor().GetFetchedJobIds(queue, from, perPage);
        if (ids.Count == 0)
        {
            return new JobList<FetchedJobDto>(Array.Empty<KeyValuePair<string, FetchedJobDto>>());
        }

        using var connection = _storage.CreateAndOpenConnection();
        var rows = QueryJobsByIds(connection, ids, includeFetchedAt: true);

        var result = new List<KeyValuePair<string, FetchedJobDto>>(ids.Count);
        foreach (var id in ids)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                result.Add(new KeyValuePair<string, FetchedJobDto>(Format(id), null!));
                continue;
            }

            var job = DeserializeJob(row, out var invocationData, out var loadException);
            result.Add(new KeyValuePair<string, FetchedJobDto>(Format(id), new FetchedJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                State = row.StateName,
                FetchedAt = row.FetchedAt
            }));
        }

        return new JobList<FetchedJobDto>(result);
    }

    /// <inheritdoc/>
    public override JobList<ProcessingJobDto> ProcessingJobs(int from, int count)
    {
        return GetJobs(from, count, ProcessingState.StateName, descending: false,
            (row, job, invocationData, loadException, stateData) => new ProcessingJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InProcessingState = IsState(row, ProcessingState.StateName),
                ServerId = stateData.TryGetValue("ServerId", out var serverId)
                    ? serverId
                    : stateData.TryGetValue("ServerName", out var serverName) ? serverName : null,
                StartedAt = row.StateChanged,
                StateData = stateData
            });
    }

    /// <inheritdoc/>
    public override JobList<ScheduledJobDto> ScheduledJobs(int from, int count)
    {
        return GetJobs(from, count, ScheduledState.StateName, descending: false,
            (row, job, invocationData, loadException, stateData) => new ScheduledJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InScheduledState = IsState(row, ScheduledState.StateName),
                EnqueueAt = GetDateTime(stateData, "EnqueueAt") ?? DateTime.MinValue,
                ScheduledAt = row.StateChanged,
                StateData = stateData
            });
    }

    /// <inheritdoc/>
    public override JobList<SucceededJobDto> SucceededJobs(int from, int count)
    {
        return GetJobs(from, count, SucceededState.StateName, descending: true,
            (row, job, invocationData, loadException, stateData) => new SucceededJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InSucceededState = IsState(row, SucceededState.StateName),
                Result = stateData.TryGetValue("Result", out var result) ? result : null,
                TotalDuration = stateData.TryGetValue("PerformanceDuration", out var duration)
                                && stateData.TryGetValue("Latency", out var latency)
                                && long.TryParse(duration, NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)
                                && long.TryParse(latency, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
                    ? d + l
                    : null,
                SucceededAt = row.StateChanged,
                StateData = stateData
            });
    }

    /// <inheritdoc/>
    public override JobList<FailedJobDto> FailedJobs(int from, int count)
    {
        return GetJobs(from, count, FailedState.StateName, descending: true,
            (row, job, invocationData, loadException, stateData) => new FailedJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InFailedState = IsState(row, FailedState.StateName),
                Reason = row.StateReason,
                ExceptionDetails = stateData.TryGetValue("ExceptionDetails", out var details) ? details : null,
                ExceptionMessage = stateData.TryGetValue("ExceptionMessage", out var message) ? message : null,
                ExceptionType = stateData.TryGetValue("ExceptionType", out var type) ? type : null,
                FailedAt = row.StateChanged,
                StateData = stateData
            });
    }

    /// <inheritdoc/>
    public override JobList<DeletedJobDto> DeletedJobs(int from, int count)
    {
        return GetJobs(from, count, DeletedState.StateName, descending: true,
            (row, job, invocationData, loadException, stateData) => new DeletedJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InDeletedState = IsState(row, DeletedState.StateName),
                DeletedAt = row.StateChanged,
                StateData = stateData
            });
    }

    /// <summary>
    /// Jobs in the Awaiting state, oldest first, with the state of the job each one waits for
    /// (<see cref="JobStorageFeatures.Monitoring.AwaitingJobs"/>).
    /// </summary>
    public override JobList<AwaitingJobDto> AwaitingJobs(int from, int count)
    {
        var awaiting = GetJobs(from, count, AwaitingState.StateName, descending: false,
            (row, job, invocationData, loadException, stateData) => new AwaitingJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                InAwaitingState = IsState(row, AwaitingState.StateName),
                AwaitingAt = row.StateChanged,
                StateData = stateData
            });

        var parentIds = awaiting
            .Where(x => x.Value is { InAwaitingState: true } && x.Value.StateData != null)
            .Select(x => x.Value.StateData.TryGetValue("ParentId", out var parent) && OracleSql.TryParseJobId(parent, out var id) ? id : (long?)null)
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .ToArray();

        if (parentIds.Length == 0)
        {
            return awaiting;
        }

        using var connection = _storage.CreateAndOpenConnection();
        var parameters = new DynamicParameters();
        var names = OracleStorageConnection.AddList(parameters, "pId", parentIds.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray());
        var parentStates = connection.Query(
            $@"SELECT ID, STATE_NAME FROM {_storage.GetTableName("JOB")} WHERE ID IN ({names})",
            parameters,
            commandTimeout: CommandTimeout)
            .ToDictionary(x => OracleSql.ToInt64(x.ID), x => (string?)x.STATE_NAME);

        foreach (var item in awaiting)
        {
            if (item.Value is { InAwaitingState: true } dto
                && dto.StateData != null
                && dto.StateData.TryGetValue("ParentId", out var parent)
                && OracleSql.TryParseJobId(parent, out var parentId)
                && parentStates.TryGetValue(parentId, out var parentState))
            {
                dto.ParentStateName = parentState;
            }
        }

        return awaiting;
    }

    /// <inheritdoc/>
    public override long EnqueuedCount(string queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return _storage.QueueProviders.GetProvider(queue).GetMonitor().GetStatistics(queue).EnqueuedCount;
    }

    /// <inheritdoc/>
    public override long FetchedCount(string queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return _storage.QueueProviders.GetProvider(queue).GetMonitor().GetStatistics(queue).FetchedCount;
    }

    /// <inheritdoc/>
    public override long ScheduledCount() => GetCountByState(ScheduledState.StateName);

    /// <inheritdoc/>
    public override long ProcessingCount() => GetCountByState(ProcessingState.StateName);

    /// <inheritdoc/>
    public override long SucceededListCount() => GetCountByState(SucceededState.StateName);

    /// <inheritdoc/>
    public override long FailedCount() => GetCountByState(FailedState.StateName);

    /// <inheritdoc/>
    public override long DeletedListCount() => GetCountByState(DeletedState.StateName);

    /// <inheritdoc/>
    public override long AwaitingCount() => GetCountByState(AwaitingState.StateName);

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> SucceededByDatesCount() => GetDailyTimeline("succeeded");

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> FailedByDatesCount() => GetDailyTimeline("failed");

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> DeletedByDatesCount() => GetDailyTimeline("deleted");

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> HourlySucceededJobs() => GetHourlyTimeline("succeeded");

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> HourlyFailedJobs() => GetHourlyTimeline("failed");

    /// <inheritdoc/>
    public override IDictionary<DateTime, long> HourlyDeletedJobs() => GetHourlyTimeline("deleted");

    /// <inheritdoc/>
    public override IList<ServerDto> Servers()
    {
        using var connection = _storage.CreateAndOpenConnection();

        var rows = connection.Query(
            $@"SELECT ID, DATA, LAST_HEARTBEAT
               FROM {_storage.GetTableName("SERVER")}
               ORDER BY ID",
            commandTimeout: CommandTimeout).ToList();

        var result = new List<ServerDto>(rows.Count);
        foreach (var row in rows)
        {
            var data = ReadServerData((string?)row.DATA);
            result.Add(new ServerDto
            {
                Name = (string)row.ID,
                Heartbeat = OracleSql.ToNullableUtc(row.LAST_HEARTBEAT),
                Queues = data?.Queues ?? Array.Empty<string>(),
                StartedAt = data?.StartedAt.HasValue == true ? OracleSql.AsUtc(data.StartedAt.Value) : DateTime.MinValue,
                WorkersCount = data?.WorkerCount ?? 0
            });
        }

        return result;
    }

    /// <inheritdoc/>
    public override JobDetailsDto? JobDetails(string jobId)
    {
        ArgumentNullException.ThrowIfNull(jobId);
        if (!OracleSql.TryParseJobId(jobId, out var id))
        {
            return null;
        }

        using var connection = _storage.CreateAndOpenConnection();

        var row = connection.QuerySingleOrDefault(
            $@"SELECT INVOCATION_DATA, ARGUMENTS, CREATED_AT, EXPIRE_AT
               FROM {_storage.GetTableName("JOB")}
               WHERE ID = :pId",
            new { pId = id },
            commandTimeout: CommandTimeout);

        if (row == null)
        {
            return null;
        }

        var parameters = connection.Query(
            $@"SELECT NAME, VALUE FROM {_storage.GetTableName("JOB_PARAMETER")}
               WHERE JOB_ID = :pId
               ORDER BY ID",
            new { pId = id },
            commandTimeout: CommandTimeout)
            .GroupBy(x => (string)x.NAME, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => (string?)x.Last().VALUE, StringComparer.Ordinal);

        var payload = (string)row.INVOCATION_DATA;
        var arguments = (string?)row.ARGUMENTS;
        var jobRow = new MonitoringJobRow { InvocationData = payload, Arguments = arguments };
        var job = DeserializeJob(jobRow, out var invocationData, out var loadException);

        if (job == null)
        {
            if (invocationData != null)
            {
                parameters["DBG_Type"] = invocationData.Type;
                parameters["DBG_Method"] = invocationData.Method;
                parameters["DBG_Args"] = invocationData.Arguments;
            }
            else
            {
                parameters["DBG_Payload"] = payload;
                parameters["DBG_Args"] = arguments;
            }
        }

        if (loadException != null)
        {
            parameters["DBG_Exception"] = (loadException.InnerException ?? loadException).Message;
        }

        var history = connection.Query(
            $@"SELECT NAME, REASON, CREATED_AT, DATA
               FROM {_storage.GetTableName("JOB_STATE")}
               WHERE JOB_ID = :pId
               ORDER BY ID DESC",
            new { pId = id },
            commandTimeout: CommandTimeout)
            .Select(x => new StateHistoryDto
            {
                StateName = (string)x.NAME,
                Reason = (string?)x.REASON,
                CreatedAt = OracleSql.AsUtc((DateTime)x.CREATED_AT),
                Data = OracleStorageConnection.DeserializeStateData((string?)x.DATA)
            })
            .ToList();

        return new JobDetailsDto
        {
            CreatedAt = OracleSql.ToNullableUtc(row.CREATED_AT),
            ExpireAt = OracleSql.ToNullableUtc(row.EXPIRE_AT),
            Job = job,
            InvocationData = invocationData,
            LoadException = loadException,
            History = history,
            Properties = parameters
        };
    }

    private JobList<EnqueuedJobDto> EnqueuedJobsByIds(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
        {
            return new JobList<EnqueuedJobDto>(Array.Empty<KeyValuePair<string, EnqueuedJobDto>>());
        }

        using var connection = _storage.CreateAndOpenConnection();
        var rows = QueryJobsByIds(connection, ids, includeFetchedAt: false);

        var result = new List<KeyValuePair<string, EnqueuedJobDto>>(ids.Count);
        foreach (var id in ids)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                result.Add(new KeyValuePair<string, EnqueuedJobDto>(Format(id), null!));
                continue;
            }

            var job = DeserializeJob(row, out var invocationData, out var loadException);
            var inEnqueued = IsState(row, EnqueuedState.StateName);
            result.Add(new KeyValuePair<string, EnqueuedJobDto>(Format(id), new EnqueuedJobDto
            {
                Job = job,
                LoadException = loadException,
                InvocationData = invocationData,
                State = row.StateName,
                InEnqueuedState = inEnqueued,
                EnqueuedAt = inEnqueued ? row.StateChanged : null,
                StateData = OracleStorageConnection.DeserializeStateData(row.StateData)
            }));
        }

        return new JobList<EnqueuedJobDto>(result);
    }

    private Dictionary<long, MonitoringJobRow> QueryJobsByIds(OracleConnection connection, IReadOnlyList<long> ids, bool includeFetchedAt)
    {
        var parameters = new DynamicParameters();
        var names = OracleStorageConnection.AddList(parameters, "pId", ids.Select(x => x.ToString(CultureInfo.InvariantCulture)).ToArray());

        var fetchedAt = includeFetchedAt
            ? $@", (SELECT MAX(q.FETCHED_AT) FROM {_storage.GetTableName("JOB_QUEUE")} q WHERE q.JOB_ID = j.ID) AS FETCHED_AT"
            : ", CAST(NULL AS TIMESTAMP) AS FETCHED_AT";

        return connection.Query(
            $@"SELECT j.ID, j.INVOCATION_DATA, j.ARGUMENTS, j.STATE_NAME,
                      s.REASON AS STATE_REASON, s.DATA AS STATE_DATA, s.CREATED_AT AS STATE_CHANGED{fetchedAt}
               FROM {_storage.GetTableName("JOB")} j
               LEFT JOIN {_storage.GetTableName("JOB_STATE")} s ON s.ID = j.STATE_ID AND s.JOB_ID = j.ID
               WHERE j.ID IN ({names})",
            parameters,
            commandTimeout: CommandTimeout)
            .Select(ToRow)
            .ToDictionary(x => x.Id);
    }

    private JobList<TDto> GetJobs<TDto>(
        int from,
        int count,
        string stateName,
        bool descending,
        Func<MonitoringJobRow, Job?, InvocationData?, JobLoadException?, Dictionary<string, string>, TDto> selector)
    {
        (from, count) = NormalizePage(from, count);
        using var connection = _storage.CreateAndOpenConnection();

        var order = descending ? "DESC" : "ASC";
        var rows = connection.Query(
            $@"SELECT j.ID, j.INVOCATION_DATA, j.ARGUMENTS, j.STATE_NAME,
                      s.REASON AS STATE_REASON, s.DATA AS STATE_DATA, s.CREATED_AT AS STATE_CHANGED,
                      CAST(NULL AS TIMESTAMP) AS FETCHED_AT
               FROM (
                 SELECT ID FROM {_storage.GetTableName("JOB")}
                 WHERE STATE_NAME = :pStateName
                 ORDER BY ID {order}
                 OFFSET :pOffset ROWS FETCH NEXT :pCount ROWS ONLY
               ) page
               JOIN {_storage.GetTableName("JOB")} j ON j.ID = page.ID
               LEFT JOIN {_storage.GetTableName("JOB_STATE")} s ON s.ID = j.STATE_ID AND s.JOB_ID = j.ID
               ORDER BY j.ID {order}",
            new { pStateName = stateName, pOffset = from, pCount = count },
            commandTimeout: CommandTimeout)
            .Select(ToRow)
            .ToList();

        var result = new List<KeyValuePair<string, TDto>>(rows.Count);
        foreach (var row in rows)
        {
            var job = DeserializeJob(row, out var invocationData, out var loadException);
            var stateData = OracleStorageConnection.DeserializeStateData(row.StateData);
            result.Add(new KeyValuePair<string, TDto>(Format(row.Id), selector(row, job, invocationData, loadException, stateData)));
        }

        return new JobList<TDto>(result);
    }

    private long GetCountByState(string stateName)
    {
        using var connection = _storage.CreateAndOpenConnection();

        return OracleSql.ToInt64(connection.ExecuteScalar(
            $@"SELECT COUNT(*) FROM (
                 SELECT ID FROM {_storage.GetTableName("JOB")}
                 WHERE STATE_NAME = :pState
                 FETCH FIRST :pLimit ROWS ONLY
               )",
            new { pState = stateName, pLimit = _storage.Options.DashboardJobListLimit },
            commandTimeout: CommandTimeout));
    }

    private Dictionary<DateTime, long> GetDailyTimeline(string type)
    {
        var endDate = DateTime.UtcNow.Date;
        var keys = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        for (var i = 0; i < 7; i++)
        {
            var date = endDate.AddDays(-i);
            keys[$"stats:{type}:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"] = date;
        }

        return GetTimeline(keys);
    }

    private Dictionary<DateTime, long> GetHourlyTimeline(string type)
    {
        var endDate = DateTime.UtcNow;
        var keys = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        for (var i = 0; i < 24; i++)
        {
            var date = endDate.AddHours(-i);
            keys[$"stats:{type}:{date.ToString("yyyy-MM-dd-HH", CultureInfo.InvariantCulture)}"] = date;
        }

        return GetTimeline(keys);
    }

    /// <summary>
    /// Sums the raw and the aggregated counter rows of each key, so the numbers are right before the aggregator
    /// has run (Hangfire.SqlServer reads only the aggregated table).
    /// </summary>
    private Dictionary<DateTime, long> GetTimeline(IReadOnlyDictionary<string, DateTime> keys)
    {
        using var connection = _storage.CreateAndOpenConnection();
        var parameters = new DynamicParameters();
        var names = OracleStorageConnection.AddList(parameters, "pKey", keys.Keys.ToArray());

        var values = connection.Query(
            $@"SELECT KEY_NAME, SUM(VALUE) AS TOTAL
               FROM (
                 SELECT KEY_NAME, VALUE FROM {_storage.GetTableName("COUNTER")} WHERE KEY_NAME IN ({names})
                 UNION ALL
                 SELECT KEY_NAME, VALUE FROM {_storage.GetTableName("AGGREGATED_COUNTER")} WHERE KEY_NAME IN ({names})
               )
               GROUP BY KEY_NAME",
            parameters,
            commandTimeout: CommandTimeout)
            .ToDictionary(x => (string)x.KEY_NAME, x => OracleSql.ToInt64(x.TOTAL), StringComparer.Ordinal);

        var result = new Dictionary<DateTime, long>();
        foreach (var pair in keys)
        {
            result[pair.Value] = values.TryGetValue(pair.Key, out var value) ? value : 0;
        }

        return result;
    }

    private (int From, int Count) NormalizePage(int from, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return (from, Math.Min(count, _storage.Options.DashboardJobListLimit));
    }

    private static Job? DeserializeJob(MonitoringJobRow row, out InvocationData? invocationData, out JobLoadException? loadException)
    {
        invocationData = null;
        loadException = null;

        try
        {
            invocationData = OracleStorageConnection.DeserializeInvocationData(row.InvocationData, row.Arguments);
        }
        catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            loadException = new JobLoadException("Could not read the job's invocation data.", ex);
            return null;
        }

        try
        {
            return invocationData.DeserializeJob();
        }
        catch (JobLoadException ex)
        {
            loadException = ex;
            return null;
        }
    }

    private static OracleStorageConnection.ServerData? ReadServerData(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return null;
        }

        var parsed = SerializationHelper.Deserialize<OracleStorageConnection.ServerData>(data);
        if (parsed is { Queues: null, StartedAt: null, WorkerCount: 0 })
        {
            // Rows written with the user's serializer settings (upstream).
            parsed = SerializationHelper.Deserialize<OracleStorageConnection.ServerData>(data, SerializationOption.User);
        }

        return parsed;
    }

    private static MonitoringJobRow ToRow(dynamic x)
    {
        return new MonitoringJobRow
        {
            Id = OracleSql.ToInt64(x.ID),
            InvocationData = (string)x.INVOCATION_DATA,
            Arguments = (string?)x.ARGUMENTS,
            StateName = (string?)x.STATE_NAME,
            StateReason = (string?)x.STATE_REASON,
            StateData = (string?)x.STATE_DATA,
            StateChanged = OracleSql.ToNullableUtc(x.STATE_CHANGED),
            FetchedAt = OracleSql.ToNullableUtc(x.FETCHED_AT)
        };
    }

    private static bool IsState(MonitoringJobRow row, string stateName)
    {
        return string.Equals(row.StateName, stateName, StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime? GetDateTime(IDictionary<string, string> data, string key)
    {
        return data.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? JobHelper.DeserializeNullableDateTime(value)
            : null;
    }

    private static string Format(long id) => id.ToString(CultureInfo.InvariantCulture);

    private sealed class MonitoringJobRow
    {
        public long Id { get; init; }

        public string InvocationData { get; init; } = string.Empty;

        public string? Arguments { get; init; }

        public string? StateName { get; init; }

        public string? StateReason { get; init; }

        public string? StateData { get; init; }

        public DateTime? StateChanged { get; init; }

        public DateTime? FetchedAt { get; init; }
    }
}
