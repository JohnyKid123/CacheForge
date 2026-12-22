using CacheForge.Application.Abstractions;
using CacheForge.Domain;
using CacheForge.UnitTests.Helpers;

namespace CacheForge.UnitTests.Caching;

public sealed class MultiTierCacheServiceTests
{
    [Fact]
    public async Task SetThenGet_IsL1Hit()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("user:1", new CacheSetRequest
        {
            Payload = CacheHarness.Json("{\"name\":\"ada\"}"),
            TtlSeconds = 30
        });

        var lookup = await harness.Cache.GetAsync("user:1");
        Assert.True(lookup.Found);
        Assert.Equal(CacheTier.L1, lookup.Tier);
        Assert.Equal(1, harness.Cache.GetStats().HitsL1);
    }

    [Fact]
    public async Task Get_Miss_IncrementsMisses()
    {
        using var harness = new CacheHarness();
        var lookup = await harness.Cache.GetAsync("missing");
        Assert.False(lookup.Found);
        Assert.Equal(CacheTier.Miss, lookup.Tier);
        Assert.Equal(1, harness.Cache.GetStats().Misses);
    }

    [Fact]
    public async Task L2Hit_PromotesToL1()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("k", new CacheSetRequest
        {
            Payload = CacheHarness.Json("{\"v\":1}"),
            TtlSeconds = 60
        });

        harness.L1.Clear();
        Assert.False(harness.L1.Contains("k"));

        var lookup = await harness.Cache.GetAsync("k");
        Assert.True(lookup.Found);
        Assert.Equal(CacheTier.L2, lookup.Tier);
        Assert.True(harness.L1.Contains("k"));

        var second = await harness.Cache.GetAsync("k");
        Assert.Equal(CacheTier.L1, second.Tier);
    }

    [Fact]
    public async Task L1Eviction_FallsBackToL2()
    {
        using var harness = new CacheHarness(maxEntries: 1);
        await harness.Cache.SetAsync("a", new CacheSetRequest { Payload = CacheHarness.Json("1"), TtlSeconds = 60 });
        await harness.Cache.SetAsync("b", new CacheSetRequest { Payload = CacheHarness.Json("2"), TtlSeconds = 60 });

        Assert.False(harness.L1.Contains("a"));
        var lookup = await harness.Cache.GetAsync("a");
        Assert.Equal(CacheTier.L2, lookup.Tier);
        Assert.True(harness.L1.Contains("a"));
    }

    [Fact]
    public async Task Delete_RemovesFromBothTiers()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("k", new CacheSetRequest { Payload = CacheHarness.Json("1"), TtlSeconds = 60 });
        Assert.True(await harness.Cache.DeleteAsync("k"));
        Assert.False(harness.L1.Contains("k"));
        Assert.Null(await harness.L2.GetAsync("k"));
        Assert.False(await harness.Cache.DeleteAsync("k"));
    }

    [Fact]
    public async Task TtlExpiration_BecomesMissAfterHardExpiry()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("k", new CacheSetRequest
        {
            Payload = CacheHarness.Json("1"),
            TtlSeconds = 5,
            StaleTtlSeconds = 5
        });

        harness.Clock.Advance(TimeSpan.FromSeconds(11));
        var lookup = await harness.Cache.GetAsync("k");
        Assert.False(lookup.Found);
        Assert.Equal(CacheTier.Miss, lookup.Tier);
    }

    [Fact]
    public async Task SoftExpiry_ServesStale()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("k", new CacheSetRequest
        {
            Payload = CacheHarness.Json("{\"v\":1}"),
            TtlSeconds = 5,
            StaleTtlSeconds = 20
        });

        harness.Clock.Advance(TimeSpan.FromSeconds(6));
        var lookup = await harness.Cache.GetAsync("k");
        Assert.True(lookup.Found);
        Assert.Equal(CacheTier.Stale, lookup.Tier);
        Assert.True(lookup.ServedStale);
        Assert.Equal(1, harness.Cache.GetStats().StaleServes);
    }

    [Fact]
    public async Task Swr_BackgroundRefresh_ReloadsOrigin()
    {
        var origin = new ControllableOrigin();
        using var harness = new CacheHarness(origin: origin);
        var fetch = new CacheFetchRequest
        {
            OriginLatencyMs = 0,
            TtlSeconds = 5,
            StaleTtlSeconds = 30
        };

        var first = await harness.Cache.FetchAsync("doc", fetch);
        Assert.Equal(CacheTier.Origin, first.Tier);
        Assert.Equal(1, origin.InvocationCount);

        harness.Clock.Advance(TimeSpan.FromSeconds(6));
        var stale = await harness.Cache.GetAsync("doc");
        Assert.Equal(CacheTier.Stale, stale.Tier);

        await WaitForAsync(() => origin.InvocationCount >= 2, TimeSpan.FromSeconds(3));
        harness.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var refreshed = await harness.Cache.GetAsync("doc");
        Assert.True(refreshed.Found);
        Assert.Equal(CacheTier.L1, refreshed.Tier);
        Assert.Equal(2, origin.InvocationCount);
    }

    [Fact]
    public async Task Fetch_SingleFlight_InvokesOriginOnce_ForFiftyCallers()
    {
        var origin = new ControllableOrigin(blockUntilReleased: true);
        using var harness = new CacheHarness(origin: origin);
        var request = new CacheFetchRequest { OriginLatencyMs = 0, TtlSeconds = 30, StaleTtlSeconds = 5 };

        var callers = Enumerable.Range(0, 50)
            .Select(_ => harness.Cache.FetchAsync("stampede", request))
            .ToArray();

        await origin.Entered.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, origin.InvocationCount);
        origin.Release();

        var results = await Task.WhenAll(callers);
        Assert.All(results, r => Assert.True(r.Found));
        Assert.Equal(1, origin.InvocationCount);
        Assert.True(harness.Cache.GetStats().CoalescedRequests >= 49);
    }

    [Fact]
    public async Task Fetch_SecondCall_IsCacheHit()
    {
        using var harness = new CacheHarness();
        var request = new CacheFetchRequest { OriginLatencyMs = 0, TtlSeconds = 30 };
        var first = await harness.Cache.FetchAsync("k", request);
        var second = await harness.Cache.FetchAsync("k", request);
        Assert.Equal(CacheTier.Origin, first.Tier);
        Assert.Equal(CacheTier.L1, second.Tier);
    }

    [Fact]
    public async Task XFetch_EarlyRefresh_RecomputesBeforeHardExpiry()
    {
        var origin = new ControllableOrigin(latencyMs: 20);
        using var harness = new CacheHarness(origin: origin, random: new FixedRandom(0.0000001), beta: 5);
        var request = new CacheFetchRequest
        {
            OriginLatencyMs = 20,
            TtlSeconds = 30,
            StaleTtlSeconds = 0,
            Beta = 5
        };

        await harness.Cache.FetchAsync("hot", request);
        Assert.Equal(1, origin.InvocationCount);

        harness.Clock.Advance(TimeSpan.FromSeconds(29));
        var second = await harness.Cache.FetchAsync("hot", request);
        Assert.Equal(CacheTier.Origin, second.Tier);
        Assert.Equal(2, origin.InvocationCount);
        Assert.True(harness.Cache.GetStats().EarlyRefreshes >= 1);
    }

    [Fact]
    public async Task XFetch_DoesNotRefresh_WhenRandomWindowIsTiny()
    {
        var origin = new ControllableOrigin();
        using var harness = new CacheHarness(origin: origin, random: new FixedRandom(0.999999), beta: 1);
        var request = new CacheFetchRequest
        {
            OriginLatencyMs = 0,
            TtlSeconds = 60,
            StaleTtlSeconds = 0,
            Beta = 1
        };

        await harness.Cache.FetchAsync("cold", request);
        var second = await harness.Cache.FetchAsync("cold", request);
        Assert.Equal(CacheTier.L1, second.Tier);
        Assert.Equal(1, origin.InvocationCount);
    }

    [Fact]
    public async Task TagInvalidation_RemovesKeysFromL1AndL2()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("p1", new CacheSetRequest
        {
            Payload = CacheHarness.Json("1"),
            TtlSeconds = 60,
            Tags = ["product:99", "tenant:42"]
        });
        await harness.Cache.SetAsync("p2", new CacheSetRequest
        {
            Payload = CacheHarness.Json("2"),
            TtlSeconds = 60,
            Tags = ["product:99"]
        });
        await harness.Cache.SetAsync("other", new CacheSetRequest
        {
            Payload = CacheHarness.Json("3"),
            TtlSeconds = 60,
            Tags = ["tenant:7"]
        });

        var removed = await harness.Cache.InvalidateTagAsync("product:99");
        Assert.Equal(2, removed);
        Assert.False((await harness.Cache.GetAsync("p1")).Found);
        Assert.False((await harness.Cache.GetAsync("p2")).Found);
        Assert.True((await harness.Cache.GetAsync("other")).Found);
        Assert.Null(await harness.L2.GetAsync("p1"));
        Assert.True(harness.Cache.GetStats().Invalidations >= 2);
    }

    [Fact]
    public async Task TagInvalidation_PublishesEvent()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("p1", new CacheSetRequest
        {
            Payload = CacheHarness.Json("1"),
            TtlSeconds = 60,
            Tags = ["product:1"]
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var enumerator = harness.Broadcaster.SubscribeAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        var moveNext = enumerator.MoveNextAsync().AsTask();
        await Task.Delay(20);
        await harness.Cache.InvalidateTagAsync("product:1");
        Assert.True(await moveNext);
        Assert.Equal("tag", enumerator.Current.Type);
        Assert.Equal("product:1", enumerator.Current.Tag);
        await enumerator.DisposeAsync();
    }

    [Fact]
    public async Task Validation_RejectsEmptyKeyAndNonPositiveTtl()
    {
        using var harness = new CacheHarness();
        await Assert.ThrowsAsync<CacheForge.Application.Caching.CacheValidationException>(
            () => harness.Cache.GetAsync(" "));
        await Assert.ThrowsAsync<CacheForge.Application.Caching.CacheValidationException>(
            () => harness.Cache.SetAsync("k", new CacheSetRequest { Payload = CacheHarness.Json("1"), TtlSeconds = 0 }));
    }

    [Fact]
    public async Task Stats_HitRatio_ReflectsHitsAndMisses()
    {
        using var harness = new CacheHarness();
        await harness.Cache.SetAsync("k", new CacheSetRequest { Payload = CacheHarness.Json("1"), TtlSeconds = 30 });
        await harness.Cache.GetAsync("k");
        await harness.Cache.GetAsync("missing");
        var stats = harness.Cache.GetStats();
        Assert.Equal(1, stats.HitsL1);
        Assert.Equal(1, stats.Misses);
        Assert.Equal(0.5, stats.HitRatio, 5);
    }

    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Condition was not met in time.");
    }
}
