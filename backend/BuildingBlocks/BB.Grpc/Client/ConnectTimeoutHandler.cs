using System.Net;
using System.Net.Sockets;

namespace BB.Grpc.Client;

/// <summary>
/// Makes <see cref="GrpcClientOptions.EffectiveConnectTimeout"/> the longest a call waits for a connection to its pod,
/// and reports that wait running out as a connection failure (<c>UNAVAILABLE</c>, retried on another pod for an
/// idempotent method, docs/plans/INTEGRATION-PLAN.md §5.3). A call the caller cancelled stays cancelled.
/// <list type="bullet">
/// <item><b>Waiting for a connection.</b> A call that needs a new connection waits in the pod's HTTP/2 connection queue.
/// SocketsHttpHandler makes one connect attempt at a time per pod and a failed attempt fails only one waiting call, so
/// when a pod refuses connections the k-th waiting call waits k connect timeouts and calls run out of their deadline
/// together. Here a call whose request has not started to send its body within the connect timeout is taken out of
/// the queue. The body starts only once the call has a stream on a connection, so a call already on the wire is
/// never cut, whatever the server's answer time; the two outcomes exclude each other.</item>
/// <item><b>A connect timeout.</b> SocketsHttpHandler reports <see cref="SocketsHttpHandler.ConnectTimeout"/> as a
/// <see cref="TaskCanceledException"/> (inner <see cref="TimeoutException"/>), which gRPC maps to <c>CANCELLED</c>, a
/// status the retry policy does not retry.</item>
/// </list>
/// Both leave as an <see cref="HttpRequestException"/> (<see cref="HttpRequestError.ConnectionError"/>) over a
/// <see cref="SocketException"/> (<see cref="SocketError.TimedOut"/>), like a refused connection: gRPC maps socket errors
/// to <c>UNAVAILABLE</c>, and <see cref="SkipRefusingRoundRobinBalancer"/> stops picking the pod.
/// </summary>
internal sealed class ConnectTimeoutHandler(HttpMessageHandler inner, TimeSpan connectTimeout, TimeProvider time) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is null)
        {
            return await SendWithoutLimitAsync(request, cancellationToken);
        }

        var wait = new ConnectionWait(request.Content, cancellationToken);
        request.Content = wait;
        using var timer = time.CreateTimer(static state => ((ConnectionWait)state!).TimeOut(), wait, connectTimeout, Timeout.InfiniteTimeSpan);
        try
        {
            return await base.SendAsync(request, wait.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && wait.TimedOut)
        {
            throw ConnectionFailure($"No connection to {request.RequestUri?.Authority} within the connect timeout of {connectTimeout.TotalMilliseconds:0} ms.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && exception.InnerException is TimeoutException)
        {
            throw ConnectionFailure($"No connection to {request.RequestUri?.Authority} within the connect timeout.", exception.InnerException);
        }
    }

    private async Task<HttpResponseMessage> SendWithoutLimitAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && exception.InnerException is TimeoutException)
        {
            throw ConnectionFailure($"No connection to {request.RequestUri?.Authority} within the connect timeout.", exception.InnerException);
        }
    }

    private static HttpRequestException ConnectionFailure(string message, Exception cause) =>
        new(HttpRequestError.ConnectionError, message, new SocketException((int)SocketError.TimedOut, cause.Message));

    /// <summary>
    /// The call's request body, which tells when the call got a stream on a connection (SocketsHttpHandler starts to
    /// send it then), and the cancellation that takes a call still waiting for one out of the queue.
    /// </summary>
    private sealed class ConnectionWait : HttpContent
    {
        private const int Waiting = 0;
        private const int Sending = 1;
        private const int Expired = 2;

        private readonly HttpContent _body;
        // Linked to the caller's token for the whole call (the response body and a streaming request body still use it
        // after the response headers), so it is disposed with the request, at the end of the call.
        private readonly CancellationTokenSource _cancel;
        private int _state;

        public ConnectionWait(HttpContent body, CancellationToken callerToken)
        {
            _body = body;
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            foreach (var header in body.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        public CancellationToken Token => _cancel.Token;

        public bool TimedOut => Volatile.Read(ref _state) == Expired;

        public void TimeOut()
        {
            if (Interlocked.CompareExchange(ref _state, Expired, Waiting) != Waiting)
            {
                return;
            }

            try
            {
                _cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The call ended meanwhile.
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            if (Interlocked.CompareExchange(ref _state, Sending, Waiting) == Expired)
            {
                // The wait ran out just before the stream was ready: the call is already being failed over, send nothing.
                return Task.FromCanceled(_cancel.Token);
            }

            return _body.CopyToAsync(stream, context, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _body.Dispose();
                _cancel.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
