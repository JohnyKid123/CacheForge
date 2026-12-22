using CacheForge.Domain;

namespace CacheForge.Application.Abstractions;

public interface ICacheMetrics
{
    void RecordL1Hit();

    void RecordL2Hit();

    void RecordMiss();

    void RecordCoalesced();

    void RecordStaleServe();

    void RecordEviction(int count = 1);

    void RecordInvalidation(int count = 1);

    void RecordOriginFetch();

    void RecordEarlyRefresh();

    CacheStats Snapshot(int l1Entries, long l1Bytes);
}
