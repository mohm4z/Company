namespace BB.Observability;

/// <summary>
/// ECS field names (docs/plans/LOGGING-PLAN.md §4). Used as log property / scope keys: the ECS formatter puts each value in
/// its ECS field instead of under <c>labels</c>.
/// </summary>
public static class LogFields
{
    public const string ServiceName = "service.name";
    public const string ServiceVersion = "service.version";
    public const string ServiceEnvironment = "service.environment";
    public const string HostName = "host.name";
    public const string TraceId = "trace.id";
    public const string SpanId = "span.id";
    public const string UserId = "user.id";
    public const string HttpRequestMethod = "http.request.method";
    public const string HttpResponseStatusCode = "http.response.status_code";
    public const string HttpRoute = "http.route";
    public const string UrlPath = "url.path";
    public const string EventDuration = "event.duration";
    public const string ErrorId = "error.id";

    /// <summary>
    /// ECS <c>error.code</c>: the error code of a failure (docs/plans/ERROR-HANDLING-PLAN.md §10): the first code of a failed
    /// answer on its request line, the code of a dead-lettered message or of a failed job run.
    /// </summary>
    public const string ErrorCode = "error.code";

    // Set from values, not from an exception: browser errors (BrowserErrors.BrowserErrorLog).
    public const string ErrorType = "error.type";
    public const string ErrorMessage = "error.message";
    public const string ErrorStackTrace = "error.stack_trace";
    public const string UserAgentOriginal = "user_agent.original";

    // Not ECS fields: string values with these names go to labels.* (labels.kafka_topic, labels.job, ...). Logged as
    // strings, also the numbers: a non-string value would go to metadata.* instead.

    /// <summary><c>labels.job</c>: the background job of a run (<see cref="BackgroundRun"/>), e.g. <c>audit-retention</c>.</summary>
    public const string Job = "job";

    /// <summary><c>labels.job_run_id</c>: the run of a business job (BB.Jobs: the Hangfire job id), e.g. <c>1042</c>.</summary>
    public const string JobRunId = "job_run_id";

    /// <summary><c>labels.grpc_service</c> / <c>labels.grpc_method</c>: the gRPC call being served (BB.Grpc).</summary>
    public const string GrpcService = "grpc_service";

    public const string GrpcMethod = "grpc_method";

    /// <summary>
    /// <c>labels.error_codes</c>: every code of a failed answer, comma-separated, when it has more than one (plan §10's
    /// <c>error.codes</c>; ECS has no such field and a label name has no dot).
    /// </summary>
    public const string ErrorCodes = "error_codes";

    public const string KafkaTopic = "kafka_topic";
    public const string KafkaPartition = "kafka_partition";
    public const string KafkaOffset = "kafka_offset";
    public const string MessageId = "message_id";
    public const string EventType = "event_type";

    // Browser errors (docs/plans/LOGGING-PLAN.md §10 "Browser errors").

    /// <summary><c>labels.error_kind</c>: <c>render</c>, <c>uncaught</c>, <c>promise</c> or <c>chunk-load</c>.</summary>
    public const string ErrorKind = "error_kind";

    /// <summary><c>labels.route</c>: the React Router pattern of the page.</summary>
    public const string Route = "route";

    /// <summary><c>labels.app_version</c>: the frontend build, also its <c>service.version</c>.</summary>
    public const string AppVersion = "app_version";

    /// <summary><c>labels.last_trace_id</c>: the trace of the last API call before the error.</summary>
    public const string LastTraceId = "last_trace_id";

    // Message template names of a browser error whose values have ECS fields of their own (error.id, error.message):
    // kept out of labels by the formatter.
    internal const string BrowserErrorId = "BrowserErrorId";
    internal const string BrowserErrorMessage = "BrowserErrorMessage";

    /// <summary>
    /// When a browser error happened, by the browser's clock: written to <c>event.created</c> by the formatter (which
    /// otherwise sets it to the log time) and kept out of labels.
    /// </summary>
    internal const string BrowserOccurredAt = "BrowserOccurredAt";
}
