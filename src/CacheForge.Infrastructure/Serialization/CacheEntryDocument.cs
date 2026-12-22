using CacheForge.Domain;

namespace CacheForge.Infrastructure.Serialization;

internal sealed class CacheEntryDocument
{
    public string Key { get; set; } = string.Empty;

    public string PayloadBase64 { get; set; } = string.Empty;

    public string ContentType { get; set; } = "application/json";

    public string[] Tags { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset SoftExpiry { get; set; }

    public DateTimeOffset HardExpiry { get; set; }

    public long ComputeDurationMs { get; set; }

    public long AccessCount { get; set; }

    public DateTimeOffset LastAccessedAt { get; set; }

    public static CacheEntryDocument FromEntry(CacheEntry entry) => new()
    {
        Key = entry.Key,
        PayloadBase64 = Convert.ToBase64String(entry.Payload),
        ContentType = entry.ContentType,
        Tags = entry.Tags.ToArray(),
        CreatedAt = entry.CreatedAt,
        SoftExpiry = entry.SoftExpiry,
        HardExpiry = entry.HardExpiry,
        ComputeDurationMs = entry.ComputeDurationMs,
        AccessCount = entry.AccessCount,
        LastAccessedAt = entry.LastAccessedAt
    };

    public CacheEntry ToEntry() => new()
    {
        Key = Key,
        Payload = Convert.FromBase64String(PayloadBase64),
        ContentType = ContentType,
        Tags = Tags,
        CreatedAt = CreatedAt,
        SoftExpiry = SoftExpiry,
        HardExpiry = HardExpiry,
        ComputeDurationMs = ComputeDurationMs,
        AccessCount = AccessCount,
        LastAccessedAt = LastAccessedAt
    };
}
