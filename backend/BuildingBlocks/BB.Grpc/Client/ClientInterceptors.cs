using System.Diagnostics;
using BB.Observability;
using BB.Observability.Errors;
using Grpc.AspNetCore.Server;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Polly;
using Polly.CircuitBreaker;

namespace BB.Grpc.Client;

/// <summary>
/// The deadline and the call context (D8): a call without a deadline gets the target's <c>Timeout</c>; a call made
/// while serving a gRPC call gets at most the incoming deadline, and the incoming cancellation when it has none of its
/// own, so a chain (Gateway → Sales) stops when the first caller gives up. A call with no deadline at all
/// (<see cref="DateTime.MaxValue"/>) is refused.
/// </summary>
internal sealed class DeadlineInterceptor(TimeSpan timeout, IHttpContextAccessor accessor, TimeProvider time) : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation) =>
        continuation(request, WithDeadline(context));

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation) =>
        continuation(request, WithDeadline(context));

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        BlockingUnaryCallContinuation<TRequest, TResponse> continuation) =>
        continuation(request, WithDeadline(context));

    internal ClientInterceptorContext<TRequest, TResponse> WithDeadline<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context)
        where TRequest : class
        where TResponse : class
    {
        var options = context.Options;
        if (options.Deadline == DateTime.MaxValue)
        {
            throw new InvalidOperationException(
                $"gRPC call {context.Method.FullName} without a deadline: every internal call must have one (D8).");
        }

        var deadline = options.Deadline ?? time.GetUtcNow().UtcDateTime + timeout;
        var cancellation = options.CancellationToken;
        if (accessor.HttpContext?.Features.Get<IServerCallContextFeature>()?.ServerCallContext is { } server)
        {
            if (server.Deadline < deadline)
            {
                deadline = server.Deadline;
            }

            if (!cancellation.CanBeCanceled)
            {
                cancellation = server.CancellationToken;
            }
        }

        return new ClientInterceptorContext<TRequest, TResponse>(
            context.Method, context.Host, options.WithDeadline(deadline).WithCancellationToken(cancellation));
    }
}

/// <summary>Counts every call this pod makes, with its final status and duration (retries included).</summary>
internal sealed class ClientMetricsInterceptor(string target) : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        var started = Stopwatch.GetTimestamp();
        var call = continuation(request, context);
        return new AsyncUnaryCall<TResponse>(
            Measure(call.ResponseAsync, context.Method.Name, started),
            call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, call.Dispose);
    }

    private async Task<TResponse> Measure<TResponse>(Task<TResponse> response, string method, long started)
    {
        try
        {
            var result = await response;
            GrpcMetrics.RecordClient(target, method, StatusCode.OK, Stopwatch.GetElapsedTime(started));
            return result;
        }
        catch (Exception exception)
        {
            GrpcMetrics.RecordClient(target, method, GrpcMetrics.StatusOf(exception), Stopwatch.GetElapsedTime(started));
            throw;
        }
    }
}

/// <summary>
/// Circuit breaker per target (Polly): after too many <c>UNAVAILABLE</c>, <c>DEADLINE_EXCEEDED</c> or
/// <c>RESOURCE_EXHAUSTED</c> answers, calls fail at once with <c>UNAVAILABLE</c> for the break duration instead of
/// each waiting for its deadline. Unary calls only.
/// </summary>
internal sealed class CircuitBreakerInterceptor(string target, ResiliencePipeline pipeline) : Interceptor
{
    public static ResiliencePipeline CreatePipeline(GrpcClientOptions.CircuitBreakerSettings settings, TimeProvider time) =>
        new ResiliencePipelineBuilder { TimeProvider = time }
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatio = settings.FailureRatio,
                MinimumThroughput = settings.MinimumThroughput,
                SamplingDuration = settings.SamplingDuration,
                BreakDuration = settings.BreakDuration,
                ShouldHandle = new PredicateBuilder().Handle<RpcException>(e =>
                    e.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.ResourceExhausted),
            })
            .Build();

    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        var started = new TaskCompletionSource<AsyncUnaryCall<TResponse>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = RunAsync(request, context, continuation, started);
        return new AsyncUnaryCall<TResponse>(
            response,
            HeadersAsync(started.Task),
            () => started.Task.IsCompletedSuccessfully && started.Task.Result is { } call ? call.GetStatus() : Broken.Status,
            () => started.Task.IsCompletedSuccessfully && started.Task.Result is { } call ? call.GetTrailers() : [],
            () =>
            {
                if (started.Task.IsCompletedSuccessfully)
                {
                    started.Task.Result?.Dispose();
                }
            });
    }

    private RpcException Broken => new(new Status(StatusCode.Unavailable, $"The circuit to '{target}' is open: too many recent failures."));

    private async Task<TResponse> RunAsync<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation,
        TaskCompletionSource<AsyncUnaryCall<TResponse>?> started)
        where TRequest : class
        where TResponse : class
    {
        try
        {
            return await pipeline.ExecuteAsync(
                async _ =>
                {
                    var call = continuation(request, context);
                    started.TrySetResult(call);
                    return await call.ResponseAsync;
                },
                CancellationToken.None);
        }
        catch (BrokenCircuitException)
        {
            started.TrySetResult(null);
            throw Broken;
        }
        finally
        {
            started.TrySetResult(null);
        }
    }

    private static async Task<Metadata> HeadersAsync<TResponse>(Task<AsyncUnaryCall<TResponse>?> started)
    {
        var call = await started;
        return call is null ? [] : await call.ResponseHeadersAsync;
    }
}

/// <summary>
/// The client side of the gRPC boundary (docs/plans/ERROR-HANDLING-PLAN.md §7): a failed call that carries no error of
/// ours (<see cref="GrpcErrors"/>: the server's <c>ErrorInfo</c>) is a transport or protocol failure only this pod knows
/// about, so it is logged here, once, with a new error id (unless the server sent its own in the <c>error-id</c>
/// trailer), and the id is added to the exception's trailers. <c>exception.ToErrors()</c> then gives the caller
/// <c>INT-PLT-0001</c> (<c>UNAVAILABLE</c>, <c>DEADLINE_EXCEEDED</c>, circuit open, limits) or <c>SYS-PLT-0001</c> with that
/// id, so the user's reference and the log meet. The status itself is unchanged (metrics, retries and the breaker see
/// the same answer). A call the caller cancelled is not a failure and passes through.
/// </summary>
internal sealed partial class ClientErrorInterceptor(string target, ILogger logger) : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request, ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        var call = continuation(request, context);
        return new AsyncUnaryCall<TResponse>(
            Observe(call.ResponseAsync, context.Method.FullName, context.Options.CancellationToken),
            call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, call.Dispose);
    }

    private async Task<TResponse> Observe<TResponse>(Task<TResponse> response, string method, CancellationToken cancellationToken)
    {
        try
        {
            return await response;
        }
        catch (RpcException exception) when (Enrich(exception, method, cancellationToken) is { } enriched)
        {
            throw enriched;
        }
    }

    /// <returns>The same failure with the error id in its trailers, or null to rethrow it unchanged.</returns>
    private RpcException? Enrich(RpcException exception, string method, CancellationToken cancellationToken)
    {
        if ((exception.StatusCode == StatusCode.Cancelled && cancellationToken.IsCancellationRequested)
            || GrpcErrors.CarriesErrors(exception))
        {
            return null;
        }

        var trailers = new Metadata();
        foreach (var entry in exception.Trailers)
        {
            trailers.Add(entry);
        }

        var errorId = exception.Trailers.GetValue(GrpcErrors.ErrorIdTrailer);
        if (string.IsNullOrEmpty(errorId))
        {
            errorId = ErrorId.New().Value;
            trailers.Add(GrpcErrors.ErrorIdTrailer, errorId);
        }

        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId }))
        {
            if (GrpcErrors.IsUnavailable(exception.StatusCode))
            {
                Unavailable(logger, target, method, exception.StatusCode);
            }
            else
            {
                Failed(logger, target, method, exception.StatusCode);
            }
        }

        return new RpcException(exception.Status, trailers, exception.Message);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "gRPC call {GrpcFullMethod} to {GrpcTarget} did not get an answer: {GrpcStatus}")]
    private static partial void Unavailable(ILogger logger, string grpcTarget, string grpcFullMethod, StatusCode grpcStatus);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "gRPC call {GrpcFullMethod} to {GrpcTarget} failed without an error of ours: {GrpcStatus}")]
    private static partial void Failed(ILogger logger, string grpcTarget, string grpcFullMethod, StatusCode grpcStatus);
}
