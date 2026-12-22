using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CacheForge.Application.Abstractions;

namespace CacheForge.Application.Caching;

/// <summary>
/// Demo origin that sleeps for a configurable latency and returns JSON.
/// </summary>
public sealed class SimulatedOriginFetcher : IOriginFetcher
{
    private long _invocations;
    private readonly ConcurrentDictionary<string, long> _byKey = new(StringComparer.Ordinal);

    public long InvocationCount => Interlocked.Read(ref _invocations);

    public long GetInvocationCount(string key) =>
        _byKey.TryGetValue(key, out var count) ? count : 0;

    public async Task<OriginFetchResult> FetchAsync(OriginFetchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Interlocked.Increment(ref _invocations);
        _byKey.AddOrUpdate(request.Key, 1, static (_, current) => current + 1);

        var stopwatch = Stopwatch.StartNew();
        if (request.LatencyMs > 0)
        {
            await Task.Delay(request.LatencyMs, cancellationToken).ConfigureAwait(false);
        }

        byte[] payload;
        if (request.PayloadOverride is { Length: > 0 })
        {
            payload = request.PayloadOverride;
        }
        else
        {
            var body = new
            {
                key = request.Key,
                value = $"origin:{request.Key}",
                fetchedAt = DateTimeOffset.UtcNow,
                simulatedLatencyMs = request.LatencyMs
            };
            payload = JsonSerializer.SerializeToUtf8Bytes(body);
        }

        stopwatch.Stop();
        var duration = Math.Max(stopwatch.ElapsedMilliseconds, request.LatencyMs);

        return new OriginFetchResult
        {
            Payload = payload,
            ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? "application/json" : request.ContentType,
            ComputeDurationMs = duration
        };
    }

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
