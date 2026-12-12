using BB.Redis;
using Microsoft.Extensions.Options;
using SignalRRedisOptions = Microsoft.AspNetCore.SignalR.StackExchangeRedis.RedisOptions;

namespace Notification.Api.Backplane;

/// <summary>
/// The SignalR Redis backplane on the <b>Coordination</b> role (docs/plans/CACHING-REALTIME-PLAN.md §6): its own multiplexer
/// (SignalR owns and disposes it) made by BB.Redis from the Coordination connection string, with every channel prefixed
/// <c>{env}:signalr:</c> (pub/sub ignores database numbers, so the prefix is the only isolation between environments).
/// The multiplexer is created on the first use of the hub and followed by <see cref="BackplaneResync"/>.
/// </summary>
internal sealed class SignalRBackplaneOptionsSetup(IRedisConnections connections, RedisKeyspace keyspace, BackplaneResync resync)
    : IConfigureOptions<SignalRRedisOptions>
{
    public const string Purpose = "signalr";

    /// <summary><c>{env}:signalr:</c>. StackExchange.Redis puts the prefix in front of SignalR's own channel names as is.</summary>
    public string ChannelPrefix => keyspace.SignalRChannelPrefix + ":";

    public void Configure(SignalRRedisOptions options) =>
        options.ConnectionFactory = async log =>
        {
            var multiplexer = await connections.ConnectSeparateAsync(RedisRole.Coordination, Purpose, ChannelPrefix, log);
            resync.Attach(multiplexer);
            return multiplexer;
        };
}
