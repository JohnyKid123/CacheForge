namespace CacheForge.Application.Abstractions;

public sealed class OriginFetchRequest
{
    public required string Key { get; init; }

    public int LatencyMs { get; init; }

    public byte[]? PayloadOverride { get; init; }

    public string ContentType { get; init; } = "application/json";
}

public sealed class OriginFetchResult
{
    public required byte[] Payload { get; init; }

    public required string ContentType { get; init; }

    public required long ComputeDurationMs { get; init; }
}

public interface IOriginFetcher
{
    long InvocationCount { get; }

    long GetInvocationCount(string key);

    Task<OriginFetchResult> FetchAsync(OriginFetchRequest request, CancellationToken cancellationToken = default);
}
