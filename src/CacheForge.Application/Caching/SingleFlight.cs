using System.Collections.Concurrent;
using CacheForge.Application.Abstractions;

namespace CacheForge.Application.Caching;

/// <summary>
/// Coalesces concurrent work for the same key onto a single in-flight task.
/// </summary>
public sealed class SingleFlight<T>
{
    private readonly ConcurrentDictionary<string, Lazy<Task<T>>> _inflight = new(StringComparer.Ordinal);
    private readonly ICacheMetrics _metrics;

    public SingleFlight(ICacheMetrics metrics)
    {
        _metrics = metrics;
    }

    public int InflightCount => _inflight.Count;

    public async Task<T> RunAsync(string key, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        while (true)
        {
            if (_inflight.TryGetValue(key, out var existing))
            {
                _metrics.RecordCoalesced();
                return await existing.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            var lazy = new Lazy<Task<T>>(
                () => ExecuteAsync(key, factory),
                LazyThreadSafetyMode.ExecutionAndPublication);

            if (_inflight.TryAdd(key, lazy))
            {
                return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<T> ExecuteAsync(string key, Func<CancellationToken, Task<T>> factory)
    {
        try
        {
            return await factory(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }
}
