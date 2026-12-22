using CacheForge.Domain;

namespace CacheForge.Application;

public sealed class CacheForgeOptions
{
    public const string SectionName = "CacheForge";

    public L1CacheOptions L1 { get; set; } = new();

    public L2CacheOptions L2 { get; set; } = new();

    public XFetchOptions XFetch { get; set; } = new();

    public int DefaultTtlSeconds { get; set; } = 60;

    public int DefaultStaleTtlSeconds { get; set; } = 0;
}

public sealed class L1CacheOptions
{
    public int MaxEntries { get; set; } = 10_000;

    public long MaxBytes { get; set; } = 64L * 1024 * 1024;

    public EvictionPolicy EvictionPolicy { get; set; } = EvictionPolicy.LRU;
}

public sealed class L2CacheOptions
{
    public string Provider { get; set; } = "Sqlite";

    public string SqlitePath { get; set; } = "cacheforge.db";

    public string RedisConnection { get; set; } = "localhost:6379";

    public string RedisKeyPrefix { get; set; } = "cacheforge:";
}

public sealed class XFetchOptions
{
    /// <summary>XFetch beta. Higher values refresh earlier.</summary>
    public double Beta { get; set; } = 1.0;
}
