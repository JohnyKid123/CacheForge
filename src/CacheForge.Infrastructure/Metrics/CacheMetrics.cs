using CacheForge.Application.Abstractions;
using CacheForge.Domain;

namespace CacheForge.Infrastructure.Metrics;

public sealed class CacheMetrics : ICacheMetrics
{
    private long _hitsL1;
    private long _hitsL2;
    private long _misses;
    private long _coalesced;
    private long _staleServes;
    private long _evictions;
    private long _invalidations;
    private long _originFetches;
    private long _earlyRefreshes;

    public void RecordL1Hit() => Interlocked.Increment(ref _hitsL1);

    public void RecordL2Hit() => Interlocked.Increment(ref _hitsL2);

    public void RecordMiss() => Interlocked.Increment(ref _misses);

    public void RecordCoalesced() => Interlocked.Increment(ref _coalesced);

    public void RecordStaleServe() => Interlocked.Increment(ref _staleServes);

    public void RecordEviction(int count = 1) => Interlocked.Add(ref _evictions, count);

    public void RecordInvalidation(int count = 1) => Interlocked.Add(ref _invalidations, count);

    public void RecordOriginFetch() => Interlocked.Increment(ref _originFetches);

    public void RecordEarlyRefresh() => Interlocked.Increment(ref _earlyRefreshes);

    public CacheStats Snapshot(int l1Entries, long l1Bytes)
    {
        return new CacheStats
        {
            HitsL1 = Interlocked.Read(ref _hitsL1),
            HitsL2 = Interlocked.Read(ref _hitsL2),
            Misses = Interlocked.Read(ref _misses),
            CoalescedRequests = Interlocked.Read(ref _coalesced),
            StaleServes = Interlocked.Read(ref _staleServes),
            Evictions = Interlocked.Read(ref _evictions),
            Invalidations = Interlocked.Read(ref _invalidations),
            OriginFetches = Interlocked.Read(ref _originFetches),
            EarlyRefreshes = Interlocked.Read(ref _earlyRefreshes),
            L1Entries = l1Entries,
            L1Bytes = l1Bytes
        };
    }
}
