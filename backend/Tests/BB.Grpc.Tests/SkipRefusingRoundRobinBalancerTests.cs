using System.Net.Sockets;
using BB.Grpc.Client;

namespace BB.Grpc.Tests;

/// <summary>
/// The pick of <see cref="SkipRefusingRoundRobinBalancer"/>: plain round-robin, a pod that refused a new connection is
/// skipped, and when every pod has refused the pick stays round-robin. The behaviour with real pods is in
/// <see cref="ClientTests"/>.
/// </summary>
public sealed class SkipRefusingRoundRobinBalancerTests
{
    [Fact]
    public void Without_refusals_the_pick_is_round_robin()
    {
        var picks = Enumerable.Range(0, 6).Select(turn => SkipRefusingRoundRobinBalancer.Picker.Choose(3, turn, _ => false));

        Assert.Equal([0, 1, 2, 0, 1, 2], picks);
    }

    [Fact]
    public void A_pod_that_refused_is_skipped_for_the_next_one()
    {
        var picks = Enumerable.Range(0, 6).Select(turn => SkipRefusingRoundRobinBalancer.Picker.Choose(3, turn, pod => pod == 1));

        Assert.Equal([0, 2, 2, 0, 2, 2], picks);
    }

    [Fact]
    public void When_every_pod_has_refused_the_pick_stays_round_robin()
    {
        var picks = Enumerable.Range(0, 4).Select(turn => SkipRefusingRoundRobinBalancer.Picker.Choose(2, turn, _ => true));

        Assert.Equal([0, 1, 0, 1], picks);
    }

    [Fact]
    public void Only_a_failure_to_connect_counts_as_a_refusal()
    {
        Assert.True(SkipRefusingRoundRobinBalancer.ReadyPod.IsConnectionFailure(
            new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (10.0.0.7:8081)", new SocketException((int)SocketError.ConnectionRefused))));
        // A connection that broke during a call, an answer, a cancellation or a success are not about new connections.
        Assert.False(SkipRefusingRoundRobinBalancer.ReadyPod.IsConnectionFailure(
            new HttpRequestException(HttpRequestError.ResponseEnded, "The response ended prematurely.")));
        Assert.False(SkipRefusingRoundRobinBalancer.ReadyPod.IsConnectionFailure(new HttpIOException(HttpRequestError.Unknown)));
        Assert.False(SkipRefusingRoundRobinBalancer.ReadyPod.IsConnectionFailure(new OperationCanceledException()));
        Assert.False(SkipRefusingRoundRobinBalancer.ReadyPod.IsConnectionFailure(null));
    }
}
