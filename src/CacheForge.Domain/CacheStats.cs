namespace CacheForge.Domain;

/// <summary>
/// Immutable snapshot of cache counters.
/// </summary>
public sealed class CacheStats
{
    public long HitsL1 { get; init; }

    public long HitsL2 { get; init; }

    public long Misses { get; init; }

    public long CoalescedRequests { get; init; }

    public long StaleServes { get; init; }

    public long Evictions { get; init; }

    public long Invalidations { get; init; }

    public long OriginFetches { get; init; }

    public long EarlyRefreshes { get; init; }

    public int L1Entries { get; init; }

    public long L1Bytes { get; init; }

    public double HitRatio
    {
        get
        {
            var hits = HitsL1 + HitsL2;
            var total = hits + Misses;
            return total == 0 ? 0d : (double)hits / total;
        }
    }
}
