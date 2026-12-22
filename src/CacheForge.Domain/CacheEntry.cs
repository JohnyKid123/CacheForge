namespace CacheForge.Domain;

/// <summary>
/// A cached value plus freshness metadata used by SWR and XFetch.
/// </summary>
public sealed class CacheEntry
{
    public required string Key { get; init; }

    /// <summary>Raw payload bytes (typically UTF-8 JSON).</summary>
    public required byte[] Payload { get; init; }

    public string ContentType { get; init; } = "application/json";

    public IReadOnlyList<string> Tags { get; init; } = [];

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Soft expiry / stale-after instant. After this the entry may be served stale.</summary>
    public DateTimeOffset SoftExpiry { get; init; }

    /// <summary>Hard expiry. After this the entry is a miss.</summary>
    public DateTimeOffset HardExpiry { get; init; }

    /// <summary>Observed origin compute time, used by XFetch early expiration.</summary>
    public long ComputeDurationMs { get; init; }

    public long AccessCount { get; set; }

    public DateTimeOffset LastAccessedAt { get; set; }

    public int PayloadSizeBytes => Payload.Length;

    public int EstimatedSizeBytes =>
        Payload.Length
        + (Key.Length * sizeof(char))
        + Tags.Sum(static tag => tag.Length * sizeof(char))
        + 64;

    public bool IsFresh(DateTimeOffset now) => now < SoftExpiry;

    public bool IsStale(DateTimeOffset now) => now >= SoftExpiry && now < HardExpiry;

    public bool IsExpired(DateTimeOffset now) => now >= HardExpiry;

    public CacheEntry Snapshot()
    {
        return new CacheEntry
        {
            Key = Key,
            Payload = Payload,
            ContentType = ContentType,
            Tags = Tags.ToArray(),
            CreatedAt = CreatedAt,
            SoftExpiry = SoftExpiry,
            HardExpiry = HardExpiry,
            ComputeDurationMs = ComputeDurationMs,
            AccessCount = AccessCount,
            LastAccessedAt = LastAccessedAt
        };
    }
}
