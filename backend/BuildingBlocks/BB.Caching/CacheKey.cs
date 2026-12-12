namespace BB.Caching;

/// <summary>
/// Keys of cached reads (docs/plans/CACHING-REALTIME-PLAN.md §4 "Configuration", §5 rule 3). Code passes
/// <c>{entity}:v{version}:{id}</c> to <c>HybridCache</c>; the service's cache adds the prefix <c>{env}:cache:{service}:</c>,
/// so the key in memory and in Redis is <c>{env}:cache:{service}:{entity}:v{version}:{id}</c>, e.g.
/// <c>dev:cache:inventory:warehouse:v1:6f0c…</c> (FusionCache appends its own wire-format marker in Redis only).
/// <para>
/// Bump <paramref name="version"/> whenever the cached type changes shape, so old and new pods of a rolling deploy
/// never read each other's entries. Keys contain ids, never personal data (names, emails, phone numbers).
/// </para>
/// </summary>
public static class CacheKey
{
    /// <summary><c>{entity}:v{version}:{id}</c>. Parts must not contain <c>:</c> or white space.</summary>
    public static string For(string entity, int version, string id)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        return $"{Part(entity, nameof(entity))}:v{version}:{Part(id, nameof(id))}";
    }

    /// <summary>A key for a <see cref="Guid"/> id (lower case, no hyphens).</summary>
    public static string For(string entity, int version, Guid id) => For(entity, version, id.ToString("N"));

    private static string Part(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Contains(':') || value.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException($"Cache key part '{value}' must not contain ':' or white space.", parameterName);
        }

        return value;
    }
}
