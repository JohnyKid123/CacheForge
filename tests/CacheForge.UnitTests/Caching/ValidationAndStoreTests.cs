using CacheForge.Application.Caching;
using CacheForge.Domain;
using CacheForge.Infrastructure.Metrics;
using CacheForge.Infrastructure.Storage;
using Microsoft.Extensions.Time.Testing;

namespace CacheForge.UnitTests.Caching;

public sealed class ValidationAndStoreTests
{
    [Fact]
    public void ValidateKey_RejectsControlCharacters()
    {
        Assert.Throws<CacheValidationException>(() => CacheKeyValidator.ValidateKey("bad\nkey"));
    }

    [Fact]
    public void ValidateKey_RejectsOverlongKey()
    {
        var key = new string('a', CacheKeyValidator.MaxKeyLength + 1);
        Assert.Throws<CacheValidationException>(() => CacheKeyValidator.ValidateKey(key));
    }

    [Fact]
    public void NormalizeTags_TrimsAndDeduplicates()
    {
        var tags = CacheKeyValidator.NormalizeTags([" a ", "a", "b", ""]);
        Assert.Equal(["a", "b"], tags);
    }

    [Fact]
    public void NormalizeTags_RejectsTooMany()
    {
        var tags = Enumerable.Range(0, CacheKeyValidator.MaxTags + 1).Select(i => "t" + i);
        Assert.Throws<CacheValidationException>(() => CacheKeyValidator.NormalizeTags(tags));
    }

    [Fact]
    public void PrometheusFormatter_ContainsRequiredMetricNames()
    {
        var stats = new CacheStats
        {
            HitsL1 = 3,
            HitsL2 = 1,
            Misses = 1,
            CoalescedRequests = 4,
            StaleServes = 2,
            Evictions = 1,
            Invalidations = 1
        };
        var text = PrometheusFormatter.Format(stats);
        Assert.Contains("cacheforge_hits_l1 3", text);
        Assert.Contains("cacheforge_hits_l2 1", text);
        Assert.Contains("cacheforge_misses 1", text);
        Assert.Contains("cacheforge_coalesced_requests 4", text);
        Assert.Contains("cacheforge_stale_serves 2", text);
        Assert.Contains("cacheforge_evictions 1", text);
        Assert.Contains("cacheforge_invalidations 1", text);
        Assert.Contains("cacheforge_hit_ratio", text);
    }

    [Fact]
    public async Task InMemoryL2_RoundTripAndTagRemoval()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var store = new InMemoryL2CacheStore(clock);
        var entry = Sample("k", ["t"]);
        await store.SetAsync(entry);
        var loaded = await store.GetAsync("k");
        Assert.NotNull(loaded);
        Assert.Equal("k", loaded!.Key);
        var keys = await store.GetKeysByTagAsync("t");
        Assert.Contains("k", keys);
        var removed = await store.RemoveByTagAsync("t");
        Assert.Contains("k", removed);
        Assert.Null(await store.GetAsync("k"));
    }

    [Fact]
    public async Task SqliteL2_PersistsAcrossInstances_AndInvalidatesTags()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cacheforge-unit-{Guid.NewGuid():N}.db");
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        try
        {
            await using (var store = new SqliteL2CacheStore(path, clock))
            {
                await store.SetAsync(Sample("alpha", ["tenant:42"]));
                await store.SetAsync(Sample("beta", ["tenant:42", "product:1"]));
                Assert.Equal(2, await store.CountAsync());
            }

            await using (var reopened = new SqliteL2CacheStore(path, clock))
            {
                var loaded = await reopened.GetAsync("alpha");
                Assert.NotNull(loaded);
                Assert.Equal(["tenant:42"], loaded!.Tags);
                var removed = await reopened.RemoveByTagAsync("tenant:42");
                Assert.Equal(2, removed.Count);
                Assert.Null(await reopened.GetAsync("alpha"));
                Assert.Null(await reopened.GetAsync("beta"));
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task SqliteL2_ExpiredEntry_IsNotReturned()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cacheforge-unit-{Guid.NewGuid():N}.db");
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        try
        {
            await using var store = new SqliteL2CacheStore(path, clock);
            await store.SetAsync(Sample("k", [], ttlSeconds: 5));
            clock.Advance(TimeSpan.FromSeconds(6));
            Assert.Null(await store.GetAsync("k"));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task SqliteL2_Remove_ReturnsFalseWhenMissing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cacheforge-unit-{Guid.NewGuid():N}.db");
        try
        {
            await using var store = new SqliteL2CacheStore(path, TimeProvider.System);
            Assert.False(await store.RemoveAsync("nope"));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public async Task InMemoryL2_ExpiredEntry_IsDropped()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var store = new InMemoryL2CacheStore(clock);
        await store.SetAsync(Sample("k", [], ttlSeconds: 2));
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Null(await store.GetAsync("k"));
    }

    private static CacheEntry Sample(string key, string[] tags, int ttlSeconds = 60) => new()
    {
        Key = key,
        Payload = "payload"u8.ToArray(),
        Tags = tags,
        CreatedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
        SoftExpiry = DateTimeOffset.Parse("2026-01-01T00:00:00Z").AddSeconds(ttlSeconds),
        HardExpiry = DateTimeOffset.Parse("2026-01-01T00:00:00Z").AddSeconds(ttlSeconds),
        ComputeDurationMs = 3,
        LastAccessedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z")
    };

    private static void TryDelete(string path)
    {
        foreach (var candidate in new[] { path, path + "-wal", path + "-shm" })
        {
            try
            {
                if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
