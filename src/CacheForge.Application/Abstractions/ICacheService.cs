using CacheForge.Domain;

namespace CacheForge.Application.Abstractions;

public sealed class CacheSetRequest
{
    public required byte[] Payload { get; init; }

    public string ContentType { get; init; } = "application/json";

    public int TtlSeconds { get; init; } = 60;

    public int StaleTtlSeconds { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public long ComputeDurationMs { get; init; }
}

public sealed class CacheFetchRequest
{
    public int OriginLatencyMs { get; init; } = 25;

    public int TtlSeconds { get; init; } = 30;

    public int StaleTtlSeconds { get; init; } = 15;

    public IReadOnlyList<string> Tags { get; init; } = [];

    public double? Beta { get; init; }

    public byte[]? PayloadOverride { get; init; }

    public string ContentType { get; init; } = "application/json";
}

public sealed class CacheLookupResult
{
    public required bool Found { get; init; }

    public CacheEntry? Entry { get; init; }

    public required CacheTier Tier { get; init; }

    public bool ServedStale { get; init; }

    public static CacheLookupResult Miss() => new()
    {
        Found = false,
        Entry = null,
        Tier = CacheTier.Miss
    };
}

public interface ICacheService
{
    Task SetAsync(string key, CacheSetRequest request, CancellationToken cancellationToken = default);

    Task<CacheLookupResult> GetAsync(string key, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default);

    Task<CacheLookupResult> FetchAsync(string key, CacheFetchRequest request, CancellationToken cancellationToken = default);

    Task<int> InvalidateTagAsync(string tag, CancellationToken cancellationToken = default);

    CacheStats GetStats();
}
