using BB.Caching.Tests.Support;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;

namespace BB.Caching.Tests;

/// <summary>docs/plans/CACHING-REALTIME-PLAN.md §5 rule 2: the invalidator runs after the commit, so it never fails the request.</summary>
public sealed class InvalidatorTests
{
    private readonly RecordingHybridCache _cache = new();
    private readonly CapturingLoggerProvider _logs = new();

    [Fact]
    public async Task Each_distinct_tag_is_removed_once_and_not_cancellably()
    {
        await Invalidator().InvalidateAsync("inventory:warehouses", "inventory:stock", "inventory:warehouses");

        Assert.Equal(["inventory:warehouses", "inventory:stock"], _cache.RemovedTags);
        Assert.All(_cache.Tokens, token => Assert.False(token.CanBeCanceled));
    }

    [Fact]
    public async Task A_cache_error_is_logged_once_per_tag_and_not_thrown()
    {
        _cache.Fail = new InvalidOperationException("Redis is gone");

        await Invalidator().InvalidateAsync("inventory:warehouses");

        var warning = Assert.Single(_logs.AtLeast(LogLevel.Warning));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("inventory:warehouses", warning.Message);
        Assert.Same(_cache.Fail, warning.Exception);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Blank_tags_are_a_programming_error(string tag)
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Invalidator().InvalidateAsync("inventory:warehouses", tag));
        Assert.Empty(_cache.RemovedTags);
    }

    private HybridCacheInvalidator Invalidator() =>
        new(_cache, LoggerFactory.Create(logging => logging.AddProvider(_logs)).CreateLogger<HybridCacheInvalidator>());

    private sealed class RecordingHybridCache : HybridCache
    {
        public List<string> RemovedTags { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Exception? Fail { get; set; }

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default)
        {
            Tokens.Add(cancellationToken);
            if (Fail is not null)
            {
                throw Fail;
            }

            RemovedTags.Add(tag);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<T> GetOrCreateAsync<TState, T>(string key, TState state, Func<TState, CancellationToken, ValueTask<T>> factory,
            HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
