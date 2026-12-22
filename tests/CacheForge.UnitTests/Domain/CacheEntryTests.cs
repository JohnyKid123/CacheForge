using CacheForge.Domain;

namespace CacheForge.UnitTests.Domain;

public sealed class CacheEntryTests
{
    private static CacheEntry Create(DateTimeOffset created, int ttlSeconds, int staleSeconds) => new()
    {
        Key = "k",
        Payload = "hello"u8.ToArray(),
        CreatedAt = created,
        SoftExpiry = created.AddSeconds(ttlSeconds),
        HardExpiry = created.AddSeconds(ttlSeconds + staleSeconds),
        ComputeDurationMs = 12,
        Tags = ["t1"]
    };

    [Fact]
    public void IsFresh_BeforeSoftExpiry()
    {
        var created = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var entry = Create(created, 10, 5);
        Assert.True(entry.IsFresh(created.AddSeconds(9)));
        Assert.False(entry.IsStale(created.AddSeconds(9)));
        Assert.False(entry.IsExpired(created.AddSeconds(9)));
    }

    [Fact]
    public void IsStale_BetweenSoftAndHardExpiry()
    {
        var created = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var entry = Create(created, 10, 5);
        var now = created.AddSeconds(12);
        Assert.False(entry.IsFresh(now));
        Assert.True(entry.IsStale(now));
        Assert.False(entry.IsExpired(now));
    }

    [Fact]
    public void IsExpired_AtHardExpiry()
    {
        var created = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var entry = Create(created, 10, 5);
        Assert.True(entry.IsExpired(created.AddSeconds(15)));
    }

    [Fact]
    public void EstimatedSize_IncludesPayloadAndKey()
    {
        var created = DateTimeOffset.UtcNow;
        var entry = Create(created, 10, 0);
        Assert.True(entry.EstimatedSizeBytes > entry.PayloadSizeBytes);
        Assert.Equal(5, entry.PayloadSizeBytes);
    }

    [Fact]
    public void Snapshot_CopiesTagsAndMetadata()
    {
        var created = DateTimeOffset.UtcNow;
        var entry = Create(created, 10, 1);
        entry.AccessCount = 4;
        var snapshot = entry.Snapshot();
        Assert.Equal(entry.Key, snapshot.Key);
        Assert.Equal(entry.Payload, snapshot.Payload);
        Assert.Equal(4, snapshot.AccessCount);
        Assert.Equal(entry.Tags, snapshot.Tags);
        Assert.NotSame(entry.Tags, snapshot.Tags);
    }
}
