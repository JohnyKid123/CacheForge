using System.Text.Json;
using System.Text.Json.Serialization;

namespace CacheForge.Api.Contracts;

public sealed class CacheSetRequestDto
{
    public JsonElement Value { get; set; }

    public int? TtlSeconds { get; set; }

    public int? StaleTtlSeconds { get; set; }

    public string[]? Tags { get; set; }

    public string? ContentType { get; set; }
}

public sealed class CacheFetchRequestDto
{
    public int? OriginLatencyMs { get; set; }

    public int? TtlSeconds { get; set; }

    public int? StaleTtlSeconds { get; set; }

    public string[]? Tags { get; set; }

    public double? Beta { get; set; }

    public JsonElement? Payload { get; set; }
}

public sealed class CacheEntryResponseDto
{
    public required string Key { get; init; }

    public required JsonElement Value { get; init; }

    public required string ContentType { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset SoftExpiry { get; init; }

    public required DateTimeOffset HardExpiry { get; init; }

    public required long ComputeDurationMs { get; init; }

    public required string Tier { get; init; }
}

public sealed class CacheStatsResponseDto
{
    [JsonPropertyName("hits_l1")]
    public long HitsL1 { get; init; }

    [JsonPropertyName("hits_l2")]
    public long HitsL2 { get; init; }

    [JsonPropertyName("misses")]
    public long Misses { get; init; }

    [JsonPropertyName("coalesced_requests")]
    public long CoalescedRequests { get; init; }

    [JsonPropertyName("stale_serves")]
    public long StaleServes { get; init; }

    [JsonPropertyName("evictions")]
    public long Evictions { get; init; }

    [JsonPropertyName("invalidations")]
    public long Invalidations { get; init; }

    [JsonPropertyName("origin_fetches")]
    public long OriginFetches { get; init; }

    [JsonPropertyName("early_refreshes")]
    public long EarlyRefreshes { get; init; }

    [JsonPropertyName("hit_ratio")]
    public double HitRatio { get; init; }

    [JsonPropertyName("l1_entries")]
    public int L1Entries { get; init; }

    [JsonPropertyName("l1_bytes")]
    public long L1Bytes { get; init; }
}

public sealed class TagInvalidationResponseDto
{
    public required string Tag { get; init; }

    public required int Invalidated { get; init; }

    public required IReadOnlyList<string> Keys { get; init; }
}
