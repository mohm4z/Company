using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BB.Redis;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Web.Bff.Auth;

/// <summary>
/// Single-flight refresh per session across every Web.Bff pod (docs/plans/AUTH-PLAN.md §12; docs/plans/CACHING-REALTIME-PLAN.md §8).
/// Identity accepts each refresh token once: a second use is treated as theft and ends the session. So every request
/// presenting the same refresh token, on any pod, at the same time or within <see cref="BffAuthOptions.RefreshSharingWindow"/>
/// after (two tabs, a retried request), shares one call to Identity and gets the same new tokens.
/// </summary>
/// <remarks>
/// <para>State in the Coordination Redis, keyed by the SHA-256 fingerprint of the refresh token (the token itself is never
/// stored in a key; it is inside the encrypted result only):</para>
/// <list type="bullet">
/// <item><c>{env}:bff:refresh:{fp}:claim</c>: <c>owner:{id}</c> while a pod is calling Identity with the token, <c>done</c>
/// after it stored the outcome. Lives as long as the refresh cookie: a token handed to Identity is never handed to it
/// again by a pod that took over.</item>
/// <item><c>…:lock</c>: the owner's liveness (<see cref="BffAuthOptions.RefreshLockTimeout"/>). A claim without lock and
/// without result means the owner died after Identity may have consumed the token: the session is over (401).</item>
/// <item><c>…:result</c>: the outcome for <see cref="BffAuthOptions.RefreshSharingWindow"/>: <c>ok:</c> + the tokens
/// encrypted with the Data Protection purpose <see cref="ResultPurpose"/>, <c>ended</c>, or briefly <c>unavailable</c>.</item>
/// <item><c>…:prev</c> / <c>…:next</c>: the chain of the session's refresh tokens (old ↔ new fingerprint).</item>
/// <item><c>{env}:bff:revoked:{fp}</c>: sign-out marked this token; written for the whole chain.</item>
/// </list>
/// <para>Each step is one Lua script, so a sign-out and an owner storing its result never interleave: either the owner
/// sees the revocation (withholds the new tokens and revokes them at Identity) or the sign-out sees the result (and
/// revokes the new tokens itself). When the Coordination Redis is unavailable a refresh answers 503 and Identity is not
/// called. Scripts build keys from a prefix (fine on a single primary with Sentinel, not on Redis Cluster).</para>
/// </remarks>
public sealed partial class RefreshCoordinator(
    IRedisConnections redis,
    RedisKeyspace keyspace,
    IDataProtectionProvider dataProtection,
    IServiceScopeFactory scopes,
    IOptions<BffAuthOptions> options,
    TimeProvider time,
    ILogger<RefreshCoordinator> logger)
{
    /// <summary>Data Protection purpose of the shared results (not readable as a cookie, and vice versa).</summary>
    public const string ResultPurpose = "Web.Bff.Auth.RefreshResult";

    /// <summary>Error of a <see cref="TokenResult"/> when the session is over without Identity saying so (revoked, owner lost).</summary>
    public const string SessionEnded = "session_ended";

    private const string OkPrefix = "ok:";
    private const string EndedValue = "ended";
    private const string UnavailableValue = "unavailable";
    private const int MaxChainSteps = 64;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan UnavailableResultLifetime = TimeSpan.FromSeconds(1);

    // Where a request stands: revoked, a stored result, now the owner, consumed long ago (replay), wait, or owner lost.
    private static readonly LuaScript BeginScript = LuaScript.Prepare(
        """
        if redis.call('EXISTS', @revoked) == 1 then return {'revoked'} end
        local result = redis.call('GET', @result)
        if result then return {'result', result} end
        local claim = redis.call('GET', @claim)
        if not claim then
          redis.call('SET', @claim, 'owner:' .. @owner, 'PX', @claimTtl)
          redis.call('SET', @lock, @owner, 'PX', @lockTtl)
          return {'owner'}
        end
        if claim == 'done' then return {'replay'} end
        if redis.call('EXISTS', @lock) == 1 then return {'wait'} end
        return {'lost'}
        """);

    // Stores the owner's outcome unless the token was revoked meanwhile. Links old → new for the chain.
    private static readonly LuaScript CompleteScript = LuaScript.Prepare(
        """
        if redis.call('GET', @lock) == @owner then redis.call('DEL', @lock) end
        if redis.call('GET', @claim) == 'owner:' .. @owner then redis.call('SET', @claim, 'done', 'KEEPTTL') end
        if redis.call('EXISTS', @revoked) == 1 then return 'revoked' end
        redis.call('SET', @result, @value, 'PX', @window)
        if @newFingerprint ~= '' then
          redis.call('SET', @next, @newFingerprint, 'PX', @linkTtl)
          redis.call('SET', @prefix .. 'refresh:' .. @newFingerprint .. ':prev', @fingerprint, 'PX', @linkTtl)
        end
        return 'stored'
        """);

    // Identity could not be reached: drop the claim so a later request may try again, tell the waiters (503).
    private static readonly LuaScript ReleaseScript = LuaScript.Prepare(
        """
        if redis.call('GET', @lock) == @owner then redis.call('DEL', @lock) end
        if redis.call('GET', @claim) == 'owner:' .. @owner then redis.call('DEL', @claim) end
        redis.call('SET', @result, @value, 'PX', @ttl)
        return 1
        """);

    // Sign-out: marks the whole chain revoked (older and newer tokens), takes the shared results out and returns them.
    private static readonly LuaScript RevokeChainScript = LuaScript.Prepare(
        """
        local results = {}
        local function mark(fp)
          redis.call('SET', @prefix .. 'revoked:' .. fp, '1', 'PX', @ttl)
          local key = @prefix .. 'refresh:' .. fp .. ':result'
          local result = redis.call('GET', key)
          if result then
            table.insert(results, result)
            redis.call('DEL', key)
          end
        end
        mark(@fingerprint)
        for _, direction in ipairs({':prev', ':next'}) do
          local fp = @fingerprint
          for _ = 1, tonumber(@maxSteps) do
            local linked = redis.call('GET', @prefix .. 'refresh:' .. fp .. direction)
            if not linked then break end
            mark(linked)
            fp = linked
          end
        end
        return results
        """);

    private readonly IDataProtector resultProtector = dataProtection.CreateProtector(ResultPurpose);

    /// <summary>
    /// New tokens for <paramref name="refreshToken"/>: from Identity (this pod owns the refresh), or the result another
    /// request already got. A failed result's <see cref="TokenResult.Error"/> is <see cref="IdentityTokenClient.Unavailable"/>
    /// (503, try again) or anything else (401, session over). A caller that goes away stops waiting; the shared call goes on.
    /// </summary>
    public async Task<TokenResult> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var fingerprint = Fingerprint(refreshToken);
        var keys = new RefreshKeys(keyspace, fingerprint);
        if (!redis.IsConnected(RedisRole.Coordination))
        {
            LogRedisUnavailable(null);
            return TokenResult.Failed(IdentityTokenClient.Unavailable);
        }

        var owner = Guid.NewGuid().ToString("N");
        var deadline = time.GetUtcNow() + options.Value.RefreshLockTimeout + TimeSpan.FromSeconds(5);
        try
        {
            while (true)
            {
                var state = (RedisResult[])(await keys.Database(redis).ScriptEvaluateAsync(BeginScript, new
                {
                    revoked = keys.Revoked,
                    result = keys.Result,
                    claim = keys.Claim,
                    @lock = keys.Lock,
                    owner,
                    claimTtl = (long)options.Value.RefreshCookieLifetime.TotalMilliseconds,
                    lockTtl = (long)options.Value.RefreshLockTimeout.TotalMilliseconds,
                }))!;

                switch ((string)state[0]!)
                {
                    case "revoked":
                        return TokenResult.Failed(SessionEnded);
                    case "result":
                        return Read((string)state[1]!);
                    case "owner":
                        // Not tied to this caller: the outcome must be stored even when the first request goes away.
                        return await Task.Run(() => OwnAsync(refreshToken, fingerprint, keys, owner), CancellationToken.None)
                            .WaitAsync(cancellationToken);
                    case "replay":
                        // Consumed and outside the sharing window: Identity's reuse detection decides (it ends the session).
                        return await CallIdentityAsync(refreshToken);
                    case "lost":
                        LogOwnerLost(fingerprint[..12]);
                        return TokenResult.Failed(SessionEnded);
                }

                // "wait": another request (here or on another pod) is calling Identity with this token.
                if (time.GetUtcNow() > deadline)
                {
                    LogOwnerLost(fingerprint[..12]);
                    return TokenResult.Failed(SessionEnded);
                }

                await Task.Delay(PollInterval, time, cancellationToken);
            }
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            LogRedisUnavailable(ex);
            return TokenResult.Failed(IdentityTokenClient.Unavailable);
        }
    }

    /// <summary>
    /// Sign-out, before the token is revoked at Identity: marks every refresh token of the session's chain revoked (older
    /// cookies cannot pick up a shared result or refresh, on any pod) and returns the newer refresh tokens found in shared
    /// results, which the caller revokes at Identity too. <see cref="ChainRevocation.Durable"/> is false when Redis could
    /// not be written (the caller answers 503 and keeps the cookie).
    /// </summary>
    public async Task<ChainRevocation> RevokeChainAsync(string refreshToken)
    {
        if (!redis.IsConnected(RedisRole.Coordination))
        {
            LogRedisUnavailable(null);
            return new ChainRevocation(false, []);
        }

        try
        {
            var results = (RedisResult[])(await redis.Coordination.GetDatabase().ScriptEvaluateAsync(RevokeChainScript, new
            {
                prefix = keyspace.Key("bff") + ":",
                fingerprint = Fingerprint(refreshToken),
                ttl = (long)options.Value.RefreshCookieLifetime.TotalMilliseconds,
                maxSteps = MaxChainSteps,
            }))!;

            var newer = results
                .Select(result => Read((string)result!))
                .Where(result => result.Succeeded && !string.IsNullOrEmpty(result.RefreshToken) && result.RefreshToken != refreshToken)
                .Select(result => result.RefreshToken!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return new ChainRevocation(true, newer);
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            LogRedisUnavailable(ex);
            return new ChainRevocation(false, []);
        }
    }

    /// <summary>Hex SHA-256 of the token: the only form in which a refresh token appears in a Redis key.</summary>
    internal static string Fingerprint(string refreshToken) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));

    internal static bool IsRedisFailure(Exception exception) => exception is RedisException or RedisTimeoutException;

    private async Task<TokenResult> OwnAsync(string refreshToken, string fingerprint, RefreshKeys keys, string owner)
    {
        var result = await CallIdentityAsync(refreshToken);
        try
        {
            if (result.Error == IdentityTokenClient.Unavailable)
            {
                await keys.Database(redis).ScriptEvaluateAsync(ReleaseScript, new
                {
                    @lock = keys.Lock,
                    claim = keys.Claim,
                    result = keys.Result,
                    owner,
                    value = UnavailableValue,
                    ttl = (long)UnavailableResultLifetime.TotalMilliseconds,
                });
                return result;
            }

            var newFingerprint = result.Succeeded && !string.IsNullOrEmpty(result.RefreshToken) ? Fingerprint(result.RefreshToken) : string.Empty;
            var stored = (string)(await keys.Database(redis).ScriptEvaluateAsync(CompleteScript, new
            {
                @lock = keys.Lock,
                claim = keys.Claim,
                revoked = keys.Revoked,
                result = keys.Result,
                next = keys.Next,
                prefix = keyspace.Key("bff") + ":",
                owner,
                value = result.Succeeded ? Protect(result) : EndedValue,
                window = (long)options.Value.RefreshSharingWindow.TotalMilliseconds,
                linkTtl = (long)options.Value.RefreshCookieLifetime.TotalMilliseconds,
                fingerprint,
                newFingerprint,
            }))!;

            if (stored == "revoked" && result.Succeeded)
            {
                // Signed out while Identity was rotating: withhold the successor and revoke it (ends the session there).
                LogSuccessorWithheld(fingerprint[..12]);
                if (!string.IsNullOrEmpty(result.RefreshToken))
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<IdentityTokenClient>().RevokeAsync(result.RefreshToken, CancellationToken.None);
                }

                return TokenResult.Failed(SessionEnded);
            }

            return result;
        }
        catch (Exception ex) when (IsRedisFailure(ex))
        {
            // Identity already answered: this caller gets the tokens. Concurrent waiters (if any) see the lock expire
            // without a result and answer 401; nobody sends the token again.
            LogRedisUnavailable(ex);
            return result;
        }
    }

    private async Task<TokenResult> CallIdentityAsync(string refreshToken)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IdentityTokenClient>().RefreshAsync(refreshToken, CancellationToken.None);
    }

    private string Protect(TokenResult result) =>
        OkPrefix + resultProtector.Protect(JsonSerializer.Serialize(
            new SharedTokens(result.AccessToken!, result.ExpiresIn, result.RefreshToken, time.GetUtcNow().ToUnixTimeMilliseconds())));

    /// <summary>A stored outcome as the caller's result; a shared access token keeps its real remaining lifetime.</summary>
    private TokenResult Read(string value)
    {
        if (value == UnavailableValue)
        {
            return TokenResult.Failed(IdentityTokenClient.Unavailable);
        }

        if (!value.StartsWith(OkPrefix, StringComparison.Ordinal))
        {
            return TokenResult.Failed(SessionEnded);
        }

        try
        {
            var shared = JsonSerializer.Deserialize<SharedTokens>(resultProtector.Unprotect(value[OkPrefix.Length..]))!;
            var elapsed = (int)((time.GetUtcNow().ToUnixTimeMilliseconds() - shared.IssuedAt) / 1000);
            return new TokenResult(shared.AccessToken, Math.Max(1, shared.ExpiresIn - Math.Max(0, elapsed)), shared.RefreshToken, null);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return TokenResult.Failed(SessionEnded);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Refresh coordination store (Coordination Redis) unavailable: refresh answers 503")]
    private partial void LogRedisUnavailable(Exception? exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "Refresh {Fingerprint}… was claimed by a pod that stopped before storing the outcome: the session is over (401), the token is not sent to Identity again")]
    private partial void LogOwnerLost(string fingerprint);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information,
        Message = "Refresh {Fingerprint}… completed after sign-out: the new tokens were withheld and revoked")]
    private partial void LogSuccessorWithheld(string fingerprint);

    private sealed record SharedTokens(string AccessToken, int ExpiresIn, string? RefreshToken, long IssuedAt);

    private sealed class RefreshKeys(RedisKeyspace keyspace, string fingerprint)
    {
        public RedisKey Claim { get; } = keyspace.Key("bff", "refresh", fingerprint, "claim");

        public RedisKey Lock { get; } = keyspace.Key("bff", "refresh", fingerprint, "lock");

        public RedisKey Result { get; } = keyspace.Key("bff", "refresh", fingerprint, "result");

        public RedisKey Next { get; } = keyspace.Key("bff", "refresh", fingerprint, "next");

        public RedisKey Revoked { get; } = keyspace.Key("bff", "revoked", fingerprint);

        public IDatabase Database(IRedisConnections connections) => connections.Coordination.GetDatabase();
    }
}

/// <summary>Outcome of <see cref="RefreshCoordinator.RevokeChainAsync"/>.</summary>
/// <param name="Durable">The revocation is stored in Redis (every pod sees it).</param>
/// <param name="NewerRefreshTokens">Successors of the signed-out token from shared results, to revoke at Identity too.</param>
public sealed record ChainRevocation(bool Durable, IReadOnlyList<string> NewerRefreshTokens);
