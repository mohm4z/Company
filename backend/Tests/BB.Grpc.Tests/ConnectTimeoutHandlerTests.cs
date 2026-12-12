using System.Net.Sockets;
using BB.Grpc.Client;

namespace BB.Grpc.Tests;

/// <summary>
/// A connect timeout must reach gRPC as a connection failure (UNAVAILABLE, retried on another pod), not as CANCELLED;
/// a caller's own cancellation stays a cancellation.
/// </summary>
public sealed class ConnectTimeoutHandlerTests
{
    [Fact]
    public async Task A_connect_timeout_becomes_a_connection_failure_over_a_timed_out_socket()
    {
        using var invoker = new HttpMessageInvoker(new ConnectTimeoutHandler(new Throwing(
            new TaskCanceledException("The operation was canceled.", new TimeoutException("A connection could not be established within the configured ConnectTimeout.")))));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "http://10.0.0.7:8081/x"), CancellationToken.None));

        Assert.Equal(HttpRequestError.ConnectionError, error.HttpRequestError);
        Assert.Contains("10.0.0.7:8081", error.Message, StringComparison.Ordinal);
        Assert.Equal(SocketError.TimedOut, Assert.IsType<SocketException>(error.InnerException).SocketErrorCode);
    }

    [Fact]
    public async Task A_call_the_caller_cancelled_stays_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var invoker = new HttpMessageInvoker(new ConnectTimeoutHandler(new Throwing(new TaskCanceledException("caller", new TimeoutException()))));

        await Assert.ThrowsAsync<TaskCanceledException>(() => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "http://10.0.0.7:8081/x"), cancelled.Token));
    }

    [Fact]
    public async Task Other_cancellations_are_not_touched()
    {
        using var invoker = new HttpMessageInvoker(new ConnectTimeoutHandler(new Throwing(new OperationCanceledException("no timeout inside"))));

        await Assert.ThrowsAsync<OperationCanceledException>(() => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "http://10.0.0.7:8081/x"), CancellationToken.None));
    }

    private sealed class Throwing(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(exception);
    }
}
