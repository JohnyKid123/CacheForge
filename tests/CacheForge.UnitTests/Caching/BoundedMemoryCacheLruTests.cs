using CacheForge.Application.Caching;
using CacheForge.Domain;

namespace CacheForge.UnitTests.Caching;

public sealed class BoundedMemoryCacheLruTests
{
    private static CacheEntry Entry(string key, int payloadSize = 8, params string[] tags) => new()
    {
        Key = key,
        Payload = Enumerable.Repeat((byte)1, payloadSize).ToArray(),
        Tags = tags,
        CreatedAt = DateTimeOffset.UtcNow,
        SoftExpiry = DateTimeOffset.UtcNow.AddMinutes(1),
        HardExpiry = DateTimeOffset.UtcNow.AddMinutes(2)
    };

    [Fact]
    public void SetAndGet_ReturnsStoredEntry()
    {
        var cache = new BoundedMemoryCache(8, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a"));
        Assert.True(cache.TryGet("a", out var found));
        Assert.Equal("a", found!.Key);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void TryGet_MissingKey_ReturnsFalse()
    {
        var cache = new BoundedMemoryCache(8, 10_000, EvictionPolicy.LRU);
        Assert.False(cache.TryGet("missing", out var found));
        Assert.Null(found);
    }

    [Fact]
    public void Lru_EvictsLeastRecentlyUsed_WhenMaxEntriesExceeded()
    {
        var cache = new BoundedMemoryCache(2, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        cache.Set(Entry("c"));
        Assert.False(cache.Contains("a"));
        Assert.True(cache.Contains("b"));
        Assert.True(cache.Contains("c"));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Lru_Get_RefreshesRecency()
    {
        var cache = new BoundedMemoryCache(2, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        Assert.True(cache.TryGet("a", out _));
        cache.Set(Entry("c"));
        Assert.True(cache.Contains("a"));
        Assert.False(cache.Contains("b"));
        Assert.True(cache.Contains("c"));
    }

    [Fact]
    public void Remove_DeletesKey()
    {
        var cache = new BoundedMemoryCache(4, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a"));
        Assert.True(cache.Remove("a"));
        Assert.False(cache.Contains("a"));
        Assert.False(cache.Remove("a"));
    }

    [Fact]
    public void Overwrite_UpdatesPayloadAndSize()
    {
        var cache = new BoundedMemoryCache(4, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a", 8));
        var before = cache.CurrentBytes;
        cache.Set(Entry("a", 64));
        Assert.True(cache.CurrentBytes > before);
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet("a", out var found));
        Assert.Equal(64, found!.Payload.Length);
    }

    [Fact]
    public void ByteBudget_EvictsUntilUnderLimit()
    {
        var cache = new BoundedMemoryCache(100, 250, EvictionPolicy.LRU);
        cache.Set(Entry("a", 80));
        cache.Set(Entry("b", 80));
        cache.Set(Entry("c", 80));
        Assert.True(cache.CurrentBytes <= 250);
        Assert.True(cache.Count < 3);
        Assert.True(cache.Contains("c"));
    }

    [Fact]
    public void RemoveByTag_RemovesAllMatchingKeys()
    {
        var cache = new BoundedMemoryCache(8, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a", 8, "tenant:1"));
        cache.Set(Entry("b", 8, "tenant:1", "product:9"));
        cache.Set(Entry("c", 8, "tenant:2"));
        var removed = cache.RemoveByTag("tenant:1");
        Assert.Equal(2, removed.Count);
        Assert.False(cache.Contains("a"));
        Assert.False(cache.Contains("b"));
        Assert.True(cache.Contains("c"));
    }

    [Fact]
    public void EvictionCallback_IsInvoked()
    {
        var evicted = new List<string>();
        var cache = new BoundedMemoryCache(1, 10_000, EvictionPolicy.LRU, e => evicted.Add(e.Key));
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        Assert.Equal(["a"], evicted);
    }

    [Fact]
    public void Clear_RemovesEverything()
    {
        var cache = new BoundedMemoryCache(4, 10_000, EvictionPolicy.LRU);
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
    }

    [Fact]
    public void ConcurrentSetsAndGets_AreThreadSafe()
    {
        var cache = new BoundedMemoryCache(64, 1_000_000, EvictionPolicy.LRU);
        Parallel.For(0, 500, i =>
        {
            var key = "k" + (i % 40);
            cache.Set(Entry(key));
            cache.TryGet(key, out _);
        });
        Assert.True(cache.Count <= 64);
        Assert.True(cache.Count > 0);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedMemoryCache(0, 10, EvictionPolicy.LRU));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoundedMemoryCache(1, 0, EvictionPolicy.LRU));
    }
}
