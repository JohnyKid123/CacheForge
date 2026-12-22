namespace CacheForge.Domain;

public sealed class InvalidationEvent
{
    public required string Type { get; init; }

    public string? Key { get; init; }

    public string? Tag { get; init; }

    public IReadOnlyList<string> Keys { get; init; } = [];

    public DateTimeOffset Timestamp { get; init; }
}
