using System.Diagnostics;
using System.Diagnostics.Metrics;
using Grpc.Core;

namespace BB.Grpc;

/// <summary>
/// gRPC metrics on the <c>Company.Grpc</c> meter, read by Prometheus through BB.Observability (docs/reference/METRICS.md):
/// <list type="bullet">
/// <item><c>grpc_server_calls_total{service,method,status,pod}</c>, <c>grpc_server_call_duration_seconds</c>: every call a
/// pod answered. The <c>pod</c> label is the answering pod, so a dashboard shows how calls spread over the pods of a
/// target (docs/plans/INTEGRATION-PLAN.md §5.3, D23).</item>
/// <item><c>grpc_client_calls_total{target,method,status,pod}</c>, <c>grpc_client_call_duration_seconds</c>: every call
/// this pod made (here <c>pod</c> is the caller).</item>
/// </list>
/// </summary>
internal static class GrpcMetrics
{
    public const string MeterName = "Company.Grpc";

    /// <summary>The pod (container host name) that records the measurement.</summary>
    public static readonly string Pod = Environment.MachineName;

    private static readonly Meter Meter = new(MeterName);

    private static readonly Counter<long> ServerCalls = Meter.CreateCounter<long>(
        "grpc.server.calls", description: "gRPC calls answered by this pod.");

    private static readonly Histogram<double> ServerDuration = Meter.CreateHistogram<double>(
        "grpc.server.call.duration", unit: "s", description: "Duration of gRPC calls answered by this pod.");

    private static readonly Counter<long> ClientCalls = Meter.CreateCounter<long>(
        "grpc.client.calls", description: "gRPC calls made by this pod.");

    private static readonly Histogram<double> ClientDuration = Meter.CreateHistogram<double>(
        "grpc.client.call.duration", unit: "s", description: "Duration of gRPC calls made by this pod, retries included.");

    public static void RecordServer(string service, string method, StatusCode status, TimeSpan elapsed)
    {
        var tags = new TagList
        {
            { "service", service },
            { "method", method },
            { "status", status.ToString() },
            { "pod", Pod },
        };
        ServerCalls.Add(1, tags);
        ServerDuration.Record(elapsed.TotalSeconds, tags);
    }

    public static void RecordClient(string target, string method, StatusCode status, TimeSpan elapsed)
    {
        var tags = new TagList
        {
            { "target", target },
            { "method", method },
            { "status", status.ToString() },
            { "pod", Pod },
        };
        ClientCalls.Add(1, tags);
        ClientDuration.Record(elapsed.TotalSeconds, tags);
    }

    /// <summary><c>/sales.internal.v1.SalesInternal/Ping</c> → (<c>sales.internal.v1.SalesInternal</c>, <c>Ping</c>).</summary>
    public static (string Service, string Method) Split(string fullMethod)
    {
        var trimmed = fullMethod.TrimStart('/');
        var slash = trimmed.LastIndexOf('/');
        return slash < 0 ? (trimmed, string.Empty) : (trimmed[..slash], trimmed[(slash + 1)..]);
    }

    public static StatusCode StatusOf(Exception exception) => exception switch
    {
        RpcException rpc => rpc.StatusCode,
        OperationCanceledException => StatusCode.Cancelled,
        _ => StatusCode.Unknown,
    };
}
