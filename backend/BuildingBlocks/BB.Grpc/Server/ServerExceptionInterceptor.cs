using BB.Observability;
using BB.Observability.Errors;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Logging;

namespace BB.Grpc.Server;

/// <summary>
/// An unexpected exception in a gRPC service (docs/plans/LOGGING-PLAN.md §6, applied to gRPC): a new error id, one error log
/// with the exception and <c>error.id</c>, and <c>INTERNAL</c> to the caller with the error id in the message and in
/// the <c>error-id</c> trailer. Never the exception's message, type or stack trace. An <see cref="RpcException"/> the
/// service throws on purpose, and a call the client cancelled, pass through unchanged.
/// </summary>
internal sealed partial class ServerExceptionInterceptor(ILogger<ServerExceptionInterceptor> logger) : Interceptor
{
    /// <summary>The trailer that carries the error id of an <c>INTERNAL</c> answer.</summary>
    public const string ErrorIdTrailer = "error-id";

    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (Exception exception) when (Translate(exception, context) is { } answer)
        {
            throw answer;
        }
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            await continuation(request, responseStream, context);
        }
        catch (Exception exception) when (Translate(exception, context) is { } answer)
        {
            throw answer;
        }
    }

    private RpcException? Translate(Exception exception, ServerCallContext context)
    {
        if (exception is RpcException
            || (exception is OperationCanceledException && context.CancellationToken.IsCancellationRequested))
        {
            return null;
        }

        var errorId = ErrorId.New();
        using (logger.BeginScope(new Dictionary<string, object> { [LogFields.ErrorId] = errorId.Value }))
        {
            Unhandled(logger, exception, context.Method);
        }

        return new RpcException(
            new Status(StatusCode.Internal, $"An unexpected error occurred. Error id: {errorId.Value}"),
            new Metadata { { ErrorIdTrailer, errorId.Value } });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unhandled exception in gRPC method {GrpcFullMethod}")]
    private static partial void Unhandled(ILogger logger, Exception exception, string grpcFullMethod);
}
