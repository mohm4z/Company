using System.Net.Sockets;

namespace BB.Grpc.Client;

/// <summary>
/// Turns a connect timeout into a connection failure. SocketsHttpHandler reports
/// <see cref="SocketsHttpHandler.ConnectTimeout"/> as a <see cref="TaskCanceledException"/> (inner
/// <see cref="TimeoutException"/>), which gRPC maps to <c>CANCELLED</c>, a status the retry policy does not retry. As an
/// <see cref="HttpRequestException"/> over a <see cref="SocketException"/> (<see cref="SocketError.TimedOut"/>) it is
/// <c>UNAVAILABLE</c>, like a refused connection (gRPC maps socket errors to <c>UNAVAILABLE</c>), so an idempotent call
/// is retried on another pod (docs/plans/INTEGRATION-PLAN.md §5.3). A call the caller cancelled stays cancelled.
/// </summary>
internal sealed class ConnectTimeoutHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && exception.InnerException is TimeoutException)
        {
            throw new HttpRequestException(
                HttpRequestError.ConnectionError,
                $"No connection to {request.RequestUri?.Authority} within the connect timeout.",
                new SocketException((int)SocketError.TimedOut, exception.InnerException.Message));
        }
    }
}
