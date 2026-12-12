using BB.Redis;

namespace BB.Caching.Tests;

/// <summary>docs/plans/CACHING-REALTIME-PLAN.md §4 key shapes and §5 rule 3 (a version in every key).</summary>
public sealed class CacheKeyTests
{
    [Fact]
    public void Key_is_entity_version_id()
    {
        Assert.Equal("warehouse:v1:42", CacheKey.For("warehouse", 1, "42"));
        Assert.Equal("warehouse:v2:42", CacheKey.For("warehouse", 2, "42"));
    }

    [Fact]
    public void Guid_ids_are_lower_case_without_hyphens()
    {
        var id = Guid.Parse("6F0C2B8E-1B9A-4A57-9D0E-3C1F7B5A2D41");

        Assert.Equal("warehouse:v1:6f0c2b8e1b9a4a579d0e3c1f7b5a2d41", CacheKey.For("warehouse", 1, id));
    }

    [Fact]
    public void With_the_service_prefix_it_is_the_platform_cache_key()
    {
        var keyspace = new RedisKeyspace("dev");

        var full = keyspace.CachePrefix("inventory") + CacheKey.For("warehouse", 1, "6f0c");

        Assert.Equal(keyspace.CacheKey("inventory", "warehouse", 1, "6f0c"), full);
        Assert.Equal("dev:cache:inventory:warehouse:v1:6f0c", full);
    }

    [Theory]
    [InlineData("ware:house", "1")]
    [InlineData("warehouse", "a b")]
    [InlineData("warehouse", "a:b")]
    [InlineData("", "1")]
    [InlineData("warehouse", " ")]
    public void Separators_and_white_space_are_rejected(string entity, string id)
    {
        Assert.ThrowsAny<ArgumentException>(() => CacheKey.For(entity, 1, id));
    }

    [Fact]
    public void Version_starts_at_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CacheKey.For("warehouse", 0, "1"));
    }
}
