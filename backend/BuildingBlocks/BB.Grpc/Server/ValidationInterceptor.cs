using BB.Domain.Errors;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.DependencyInjection;

namespace BB.Grpc.Server;

/// <summary>One invalid field of a gRPC request.</summary>
public sealed record GrpcFieldError(string Field, string Description);

/// <summary>
/// Checks a gRPC request before the service sees it. Register one per request type
/// (<c>services.AddSingleton&lt;IGrpcRequestValidator&lt;PingRequest&gt;, PingRequestValidator&gt;()</c>).
/// </summary>
public interface IGrpcRequestValidator<in TRequest>
{
    IEnumerable<GrpcFieldError> Validate(TRequest request);
}

/// <summary>
/// Runs the request's <see cref="IGrpcRequestValidator{TRequest}"/>, if any: invalid → <c>INVALID_ARGUMENT</c>, with one
/// <c>ErrorInfo</c> per field (<c>SYS-PLT-0009</c>, the field and its description) and the field errors as a
/// <c>google.rpc.BadRequest</c> in the <c>grpc-status-details-bin</c> trailer (<see cref="GrpcErrors"/>; readable with
/// <c>RpcException.ToErrors()</c> or <c>GetRpcStatus()</c>).
/// </summary>
internal sealed class ValidationInterceptor(IServiceProvider services) : Interceptor
{
    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        Validate(request, context);
        return continuation(request, context);
    }

    public override Task ServerStreamingServerHandler<TRequest, TResponse>(
        TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context,
        ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        Validate(request, context);
        return continuation(request, responseStream, context);
    }

    private void Validate<TRequest>(TRequest request, ServerCallContext context)
    {
        var provider = context.GetHttpContext()?.RequestServices ?? services;
        var errors = provider.GetServices<IGrpcRequestValidator<TRequest>>()
            .SelectMany(validator => validator.Validate(request))
            .ToList();
        if (errors.Count == 0)
        {
            return;
        }

        // One ErrorInfo per field (SYS-PLT-0009: the request of another service broke the contract) and the BadRequest.
        var status = GrpcErrors.ToRpcStatus(errors
            .Select(e => PlatformErrorCodes.Request.Malformed.ToError() with { Field = e.Field, Message = e.Description })
            .ToList());
        status.Message = "The request is invalid: " + string.Join("; ", errors.Select(e => $"{e.Field}: {e.Description}"));
        throw status.ToRpcException();
    }
}
