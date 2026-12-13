using System.Net;
using System.Net.Sockets;
using BB.Grpc.Client;
using BB.Grpc.Tests.Support;

namespace BB.Grpc.Tests;

/// <summary>
/// A call waits at most the connect timeout for a connection to its pod, and a connect timeout or that wait running out
/// reaches gRPC as a connection failure (UNAVAILABLE, retried on another pod), not as CANCELLED; a call already on the
/// wire is never cut, and a caller's own cancellation stays a cancellation. The clock is manual: nothing here depends on
/// how fast the machine is.
/// </summary>
public sealed class ConnectTimeoutHandlerTests
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private readonly ManualTime _time = new();

    [Fact]
    public async Task A_connect_timeout_becomes_a_connection_failure_over_a_timed_out_socket()
    {
        using var invoker = Invoker(new Throwing(
            new TaskCanceledException("The operation was canceled.", new TimeoutException("A connection could not be established within the configured ConnectTimeout."))));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(Request(), CancellationToken.None));

        AssertConnectionFailure(error);
    }

    [Fact]
    public async Task A_call_the_caller_cancelled_stays_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var invoker = Invoker(new Throwing(new TaskCanceledException("caller", new TimeoutException())));

        await Assert.ThrowsAsync<TaskCanceledException>(() => invoker.SendAsync(Request(), cancelled.Token));
    }

    [Fact]
    public async Task Other_cancellations_are_not_touched()
    {
        using var invoker = Invoker(new Throwing(new OperationCanceledException("no timeout inside")));

        await Assert.ThrowsAsync<OperationCanceledException>(() => invoker.SendAsync(Request(), CancellationToken.None));
    }

    [Fact]
    public async Task A_call_that_gets_no_connection_within_the_connect_timeout_fails_as_a_connection_failure()
    {
        var pool = new QueuedPool();
        using var invoker = Invoker(pool);

        var call = invoker.SendAsync(Request(), CancellationToken.None);
        await pool.Queued.Task;
        _time.Advance(ConnectTimeout - TimeSpan.FromMilliseconds(1));
        Assert.False(call.IsCompleted);
        _time.Advance(TimeSpan.FromMilliseconds(1));

        AssertConnectionFailure(await Assert.ThrowsAsync<HttpRequestException>(() => call));
    }

    [Fact]
    public async Task A_call_on_the_wire_is_not_cut_by_the_connect_timeout_and_its_body_and_headers_pass_unchanged()
    {
        var pod = new ConnectedPod();
        using var invoker = Invoker(pod);

        var call = invoker.SendAsync(Request(), CancellationToken.None);
        await pod.Sent.Task;
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(call.IsCompleted);
        pod.Answer.SetResult();

        using var response = await call;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("payload", pod.Body);
        Assert.Equal("application/grpc", pod.ContentType);
    }

    [Fact]
    public async Task A_caller_cancelling_a_call_that_waits_for_a_connection_gets_a_cancellation()
    {
        var pool = new QueuedPool();
        using var invoker = Invoker(pool);
        using var caller = new CancellationTokenSource();

        var call = invoker.SendAsync(Request(), caller.Token);
        await pool.Queued.Task;
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task A_call_whose_wait_ran_out_sends_nothing_when_a_connection_comes_just_after()
    {
        var pool = new LateConnection();
        using var invoker = Invoker(pool);

        var call = invoker.SendAsync(Request(), CancellationToken.None);
        await pool.Queued.Task;
        _time.Advance(ConnectTimeout);
        pool.Connected.SetResult();

        AssertConnectionFailure(await Assert.ThrowsAsync<HttpRequestException>(() => call));
        Assert.Equal(0, pool.BytesSent);
    }

    private HttpMessageInvoker Invoker(HttpMessageHandler inner) => new(new ConnectTimeoutHandler(inner, ConnectTimeout, _time));

    private static HttpRequestMessage Request() => new(HttpMethod.Post, "http://10.0.0.7:8081/x")
    {
        Content = new StringContent("payload", System.Text.Encoding.UTF8, "application/grpc"),
    };

    private static void AssertConnectionFailure(HttpRequestException error)
    {
        Assert.Equal(HttpRequestError.ConnectionError, error.HttpRequestError);
        Assert.Contains("10.0.0.7:8081", error.Message, StringComparison.Ordinal);
        Assert.Equal(SocketError.TimedOut, Assert.IsType<SocketException>(error.InnerException).SocketErrorCode);
    }

    private sealed class Throwing(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromException<HttpResponseMessage>(exception);
    }

    /// <summary>A pod's connection queue that never gets a connection: the call waits until it is cancelled.</summary>
    private sealed class QueuedPool : HttpMessageHandler
    {
        public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Queued.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    /// <summary>A connection at once: the body is sent, the answer comes when the test says so.</summary>
    private sealed class ConnectedPod : HttpMessageHandler
    {
        public TaskCompletionSource Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Body { get; private set; }

        public string? ContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var wire = new MemoryStream();
            await request.Content!.CopyToAsync(wire, cancellationToken);
            Body = System.Text.Encoding.UTF8.GetString(wire.ToArray());
            ContentType = request.Content.Headers.ContentType?.MediaType;
            Sent.SetResult();
            await Answer.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    /// <summary>A connection that comes right after the wait ran out, from a queue that does not watch the token.</summary>
    private sealed class LateConnection : HttpMessageHandler
    {
        public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long BytesSent { get; private set; } = -1;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Queued.SetResult();
            await Connected.Task;
            using var wire = new MemoryStream();
            try
            {
                await request.Content!.CopyToAsync(wire, CancellationToken.None);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            finally
            {
                BytesSent = wire.Length;
            }
        }
    }
}
