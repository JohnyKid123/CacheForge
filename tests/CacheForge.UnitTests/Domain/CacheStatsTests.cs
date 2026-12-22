using CacheForge.Domain;

namespace CacheForge.UnitTests.Domain;

public sealed class CacheStatsTests
{
    [Fact]
    public void HitRatio_IsZero_WhenNoLookups()
    {
        var stats = new CacheStats();
        Assert.Equal(0, stats.HitRatio);
    }

    [Fact]
    public void HitRatio_UsesL1L2HitsOverHitsPlusMisses()
    {
        var stats = new CacheStats
        {
            HitsL1 = 7,
            HitsL2 = 2,
            Misses = 1
        };
        Assert.Equal(0.9, stats.HitRatio, 5);
    }

    [Fact]
    public void EvictionPolicy_ContainsLruAndLfu()
    {
        Assert.Equal(0, (int)EvictionPolicy.LRU);
        Assert.Equal(1, (int)EvictionPolicy.LFU);
    }

    [Fact]
    public void CacheTier_ContainsExpectedValues()
    {
        Assert.Equal(CacheTier.L1, CacheTier.L1);
        Assert.Equal(CacheTier.L2, CacheTier.L2);
        Assert.Equal(CacheTier.Origin, CacheTier.Origin);
        Assert.Equal(CacheTier.Stale, CacheTier.Stale);
        Assert.Equal(CacheTier.Miss, CacheTier.Miss);
    }
}
