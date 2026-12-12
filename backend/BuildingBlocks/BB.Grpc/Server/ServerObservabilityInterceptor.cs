using System.Diagnostics;
using BB.Observability;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;

namespace BB.Grpc.Server;

/// <summary>
/// The outermost server interceptor: every log line of the call carries <c>labels.grpc_service</c> and
/// <c>labels.grpc_method</c>, and the call is counted per pod (<see cref="GrpcMetrics"/>). The trace comes from the
/// incoming <c>traceparent</c> metadata through ASP.NET Core's request activity.
/// </summary>
internal sealed class ServerObservabilityInterceptor(ILogger<ServerObservabilityInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var (service, method) = GrpcMetrics.Split(context.Method);
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            [LogFields.GrpcService] = service,
            [LogFields.GrpcMethod] = method,
        });
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await continuation(request, context);
            GrpcMetrics.RecordServer(service, method, context.Status.StatusCode, Stopwatch.GetElapsedTime(started));
            return response;
        }
        catch (Exception exception)
        {
            GrpcMetrics.RecordServer(service, method, GrpcMetrics.StatusOf(exception), Stopwatch.GetElapsedTime(started));
            throw;
        }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        var (service, method) = GrpcMetrics.Split(context.Method);
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            [LogFields.GrpcService] = service,
            [LogFields.GrpcMethod] = method,
        });
        var started = Stopwatch.GetTimestamp();
        try
        {
            await continuation(request, responseStream, context);
            GrpcMetrics.RecordServer(service, method, context.Status.StatusCode, Stopwatch.GetElapsedTime(started));
        }
        catch (Exception exception)
        {
            GrpcMetrics.RecordServer(service, method, GrpcMetrics.StatusOf(exception), Stopwatch.GetElapsedTime(started));
            throw;
        }
    }
}
