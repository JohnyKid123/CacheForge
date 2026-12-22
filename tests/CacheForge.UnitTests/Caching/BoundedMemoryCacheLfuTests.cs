using CacheForge.Application.Caching;
using CacheForge.Domain;

namespace CacheForge.UnitTests.Caching;

public sealed class BoundedMemoryCacheLfuTests
{
    private static CacheEntry Entry(string key, int payloadSize = 8, params string[] tags) => new()
    {
        Key = key,
        Payload = Enumerable.Repeat((byte)2, payloadSize).ToArray(),
        Tags = tags,
        CreatedAt = DateTimeOffset.UtcNow,
        SoftExpiry = DateTimeOffset.UtcNow.AddMinutes(1),
        HardExpiry = DateTimeOffset.UtcNow.AddMinutes(2)
    };

    [Fact]
    public void Lfu_EvictsLeastFrequentlyUsed()
    {
        var cache = new BoundedMemoryCache(3, 10_000, EvictionPolicy.LFU);
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        cache.Set(Entry("c"));
        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));
        cache.Set(Entry("d"));
        Assert.True(cache.Contains("a"));
        Assert.True(cache.Contains("b"));
        Assert.False(cache.Contains("c"));
        Assert.True(cache.Contains("d"));
    }

    [Fact]
    public void Lfu_TieBreaksByLeastRecentlyUsedWithinFrequency()
    {
        var cache = new BoundedMemoryCache(2, 10_000, EvictionPolicy.LFU);
        cache.Set(Entry("a"));
        cache.Set(Entry("b"));
        cache.Set(Entry("c"));
        Assert.False(cache.Contains("a"));
        Assert.True(cache.Contains("b"));
        Assert.True(cache.Contains("c"));
    }

    [Fact]
    public void Lfu_GetIncrementsFrequency()
    {
        var cache = new BoundedMemoryCache(2, 10_000, EvictionPolicy.LFU);
        cache.Set(Entry("hot"));
        cache.Set(Entry("cold"));
        Assert.True(cache.TryGet("hot", out var hot));
        Assert.True(hot!.AccessCount >= 1);
        cache.Set(Entry("new"));
        Assert.True(cache.Contains("hot"));
        Assert.False(cache.Contains("cold"));
    }

    [Fact]
    public void Lfu_ByteBudget_EvictsLowFrequencyEntries()
    {
        var cache = new BoundedMemoryCache(100, 400, EvictionPolicy.LFU);
        cache.Set(Entry("a", 80));
        cache.Set(Entry("b", 80));
        Assert.True(cache.TryGet("a", out _));
        cache.Set(Entry("c", 80));
        Assert.True(cache.CurrentBytes <= 400);
        Assert.True(cache.Contains("a"));
        Assert.True(cache.Contains("c"));
        Assert.False(cache.Contains("b"));
    }

    [Fact]
    public void Lfu_RemoveAndTagInvalidation()
    {
        var cache = new BoundedMemoryCache(8, 10_000, EvictionPolicy.LFU);
        cache.Set(Entry("a", 8, "g"));
        cache.Set(Entry("b", 8, "g"));
        cache.Set(Entry("c", 8, "h"));
        Assert.True(cache.Remove("c"));
        var removed = cache.RemoveByTag("g");
        Assert.Equal(2, removed.Count);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Lfu_Overwrite_DoesNotGrowCount()
    {
        var cache = new BoundedMemoryCache(4, 10_000, EvictionPolicy.LFU);
        cache.Set(Entry("a", 8));
        cache.Set(Entry("a", 16));
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet("a", out var found));
        Assert.Equal(16, found!.Payload.Length);
    }
}
