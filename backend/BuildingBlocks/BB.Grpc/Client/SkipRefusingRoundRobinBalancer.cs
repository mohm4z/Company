using Grpc.Net.Client.Balancer;
using Grpc.Net.Client.Configuration;
using Microsoft.Extensions.Logging;

namespace BB.Grpc.Client;

/// <summary>
/// Round-robin over the ready pods (D23) that skips a pod whose new connection has just failed, until that pod's
/// sub-connection has connected again (docs/plans/INTEGRATION-PLAN.md §5.3).
/// <para>
/// Grpc.Net.Client keeps a sub-connection Ready while any stream of its pod is open; it does not see the HTTP/2 GOAWAY
/// of a pod that is stopping. While that pod's old connection finishes its running calls it refuses new connections,
/// yet the built-in round-robin still sends it every third call, and the retry of <c>UNAVAILABLE</c> is picked the same
/// way: a call whose attempts all land there fails. Here the first attempt that cannot connect to the pod (refused, or
/// no connection within the connect timeout, <see cref="ConnectTimeoutHandler"/>) makes every later pick skip it, so
/// retries go to the other pods. The pod is picked again once its sub-connection has left the Ready state and come
/// back (a new connection succeeded). When every ready pod has refused, picking stays plain round-robin.
/// </para>
/// </summary>
internal sealed partial class SkipRefusingRoundRobinBalancer : SubchannelsLoadBalancer
{
    public const string PolicyName = "bb_round_robin";

    private readonly ILogger _logger;
    private readonly StateTracker _tracker;

    private SkipRefusingRoundRobinBalancer(StateTracker tracker, ILoggerFactory loggerFactory)
        : base(tracker, loggerFactory)
    {
        _tracker = tracker;
        _logger = loggerFactory.CreateLogger("BB.Grpc.Client.Balancer");
    }

    public static SkipRefusingRoundRobinBalancer Create(LoadBalancerOptions options) =>
        new(new StateTracker(options.Controller), options.LoggerFactory);

    protected override SubchannelPicker CreatePicker(IReadOnlyList<Subchannel> readySubchannels) =>
        new Picker(_tracker.ReadyPods(readySubchannels, _logger), Random.Shared.Next(readySubchannels.Count));

    /// <summary>The configuration that selects this balancer in a channel's service config.</summary>
    public static LoadBalancingConfig Config() => new(PolicyName);

    /// <summary>
    /// One ready period of one sub-connection. A sub-connection that leaves the Ready state and comes back gets a new
    /// one, so a failure reported late for an earlier period changes nothing.
    /// </summary>
    internal sealed class ReadyPod(Subchannel subchannel, ILogger logger) : ISubchannelCallTracker
    {
        private int _refused;

        public Subchannel Subchannel { get; } = subchannel;

        public bool Refused => Volatile.Read(ref _refused) == 1;

        public void Start()
        {
        }

        public void Complete(CompletionContext context)
        {
            if (IsConnectionFailure(context.Error) && Interlocked.Exchange(ref _refused, 1) == 0)
            {
                Log.PodRefused(logger, context.Address?.ToString() ?? Subchannel.ToString());
            }
        }

        /// <summary>The attempt got no connection to the pod (refused, unreachable, or the connect timeout).</summary>
        internal static bool IsConnectionFailure(Exception? error) =>
            error is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError };
    }

    internal sealed class Picker(IReadOnlyList<ReadyPod> pods, long start) : SubchannelPicker
    {
        private readonly Func<int, bool> _refused = i => pods[i].Refused;
        private long _next = start;

        public override PickResult Pick(PickContext context)
        {
            var pod = pods[Choose(pods.Count, Interlocked.Increment(ref _next), _refused)];
            return PickResult.ForSubchannel(pod.Subchannel, pod);
        }

        /// <summary>The pod at <paramref name="turn"/>, or the next one that has not refused; that one when all have.</summary>
        internal static int Choose(int count, long turn, Func<int, bool> refused)
        {
            var first = (int)(turn % count);
            for (var i = 0; i < count; i++)
            {
                var index = (first + i) % count;
                if (!refused(index))
                {
                    return index;
                }
            }

            return first;
        }
    }

    /// <summary>
    /// Passes everything to the channel and keeps the ready periods: the base balancer asks for a picker over the ready
    /// sub-connections after every state change, and a sub-connection missing from one such list has left Ready.
    /// </summary>
    private sealed class StateTracker(IChannelControlHelper channel) : IChannelControlHelper
    {
        private Dictionary<Subchannel, ReadyPod> _ready = [];

        // The base balancer calls CreatePicker and UpdateState one at a time (under the channel's lock).
        public IReadOnlyList<ReadyPod> ReadyPods(IReadOnlyList<Subchannel> readySubchannels, ILogger logger)
        {
            var next = new Dictionary<Subchannel, ReadyPod>(readySubchannels.Count);
            foreach (var subchannel in readySubchannels)
            {
                next[subchannel] = _ready.TryGetValue(subchannel, out var pod) ? pod : new ReadyPod(subchannel, logger);
            }

            _ready = next;
            return [.. readySubchannels.Select(s => next[s])];
        }

        public Subchannel CreateSubchannel(SubchannelOptions options) => channel.CreateSubchannel(options);

        public void RefreshResolver() => channel.RefreshResolver();

        public void UpdateState(BalancerState state)
        {
            if (state.Picker is not Picker)
            {
                // No ready sub-connection at all (connecting or failing): every ready period has ended.
                _ready = [];
            }

            channel.UpdateState(state);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "gRPC pod {Address} refused a new connection; calls skip it until it has connected again")]
        public static partial void PodRefused(ILogger logger, string address);
    }
}

/// <summary>Registers <see cref="SkipRefusingRoundRobinBalancer"/> with the channels (through their service provider).</summary>
internal sealed class SkipRefusingRoundRobinBalancerFactory : LoadBalancerFactory
{
    public override string Name => SkipRefusingRoundRobinBalancer.PolicyName;

    public override LoadBalancer Create(LoadBalancerOptions options) => SkipRefusingRoundRobinBalancer.Create(options);
}
