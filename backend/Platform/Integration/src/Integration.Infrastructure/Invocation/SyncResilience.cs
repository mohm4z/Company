using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Integration.Domain.Connections;
using Polly;
using Polly.CircuitBreaker;

namespace Integration.Infrastructure.Invocation;

/// <summary>How one attempt of a vendor call ended, as the circuit breaker sees it.</summary>
internal enum AttemptKind
{
    Success,
    Rejected,
    Invalid,
    Transient,
    Permanent,
    Timeout,
    CallerGone,
    LimitReached,
    NotConfigured,
    Crashed,
}

/// <summary>
/// The sync resilience state of this pod (docs/plans/INTEGRATION-PLAN.md §7 step 5, §15): per (connection, operation) a
/// circuit breaker, a concurrency limiter and an optional rate limiter, built from the operation's policy. A changed
/// policy (other values) replaces the state; the breaker's counts start again. Per pod, as §15 says: a shared (Redis)
/// breaker and distributed limits are §19.
/// </summary>
internal sealed class SyncResilience(TimeProvider time)
{
    /// <summary>The breaker's sampling window (the policy sets the ratio, the minimum throughput and the break).</summary>
    public static readonly TimeSpan SamplingDuration = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<(string Connection, string Operation), State> _states = new();

    public State For(string connectionId, string operationId, PolicyValues policy)
    {
        var key = (connectionId, operationId);
        while (true)
        {
            if (_states.TryGetValue(key, out var existing))
            {
                if (existing.Policy == policy)
                {
                    return existing;
                }

                var replacement = new State(connectionId, operationId, policy, time);
                if (_states.TryUpdate(key, replacement, existing))
                {
                    existing.Dispose();
                    return replacement;
                }

                replacement.Dispose();
                continue;
            }

            var created = new State(connectionId, operationId, policy, time);
            if (_states.TryAdd(key, created))
            {
                return created;
            }

            created.Dispose();
        }
    }

    /// <summary>Every state this pod holds (for the circuit-state gauge).</summary>
    public IEnumerable<State> States => _states.Values;

    internal sealed class State : IDisposable
    {
        private readonly CircuitBreakerStateProvider _circuit = new();

        public State(string connectionId, string operationId, PolicyValues policy, TimeProvider time)
        {
            ConnectionId = connectionId;
            OperationId = operationId;
            Policy = policy;
            Breaker = new ResiliencePipelineBuilder<AttemptKind> { TimeProvider = time }
                .AddCircuitBreaker(new CircuitBreakerStrategyOptions<AttemptKind>
                {
                    FailureRatio = policy.BreakerFailureRatioPercent / 100d,
                    MinimumThroughput = policy.BreakerMinimumThroughput,
                    SamplingDuration = SamplingDuration,
                    BreakDuration = TimeSpan.FromSeconds(policy.BreakerBreakSeconds),
                    StateProvider = _circuit,
                    // Only "the vendor did not answer well" counts: 5xx, refused connections, timeouts. A business
                    // answer, our own limits and a caller that went away do not.
                    ShouldHandle = args => ValueTask.FromResult(args.Outcome.Result is AttemptKind.Transient or AttemptKind.Timeout),
                })
                .Build();
            Concurrency = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = policy.ConcurrencyLimit,
                QueueLimit = 0,
            });
            Rate = policy.RateLimitPerSecond > 0
                ? new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
                {
                    TokenLimit = policy.RateLimitPerSecond,
                    TokensPerPeriod = policy.RateLimitPerSecond,
                    ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                    QueueLimit = 0,
                    AutoReplenishment = true,
                })
                : null;
        }

        public string ConnectionId { get; }

        public string OperationId { get; }

        public PolicyValues Policy { get; }

        public ResiliencePipeline<AttemptKind> Breaker { get; }

        public ConcurrencyLimiter Concurrency { get; }

        public RateLimiter? Rate { get; }

        public CircuitState Circuit => _circuit.CircuitState;

        public void Dispose()
        {
            Concurrency.Dispose();
            Rate?.Dispose();
        }
    }
}
