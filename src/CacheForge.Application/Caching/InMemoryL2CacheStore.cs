using System.Collections.Concurrent;
using CacheForge.Application.Abstractions;
using CacheForge.Domain;

namespace CacheForge.Application.Caching;

/// <summary>
/// In-process L2 store used by unit tests and as a lightweight fallback.
/// </summary>
public sealed class InMemoryL2CacheStore : IL2CacheStore
{
    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _tags = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;

    public InMemoryL2CacheStore(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    public Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_entries.TryGetValue(key, out var entry))
        {
            return Task.FromResult<CacheEntry?>(null);
        }

        if (entry.IsExpired(_clock.GetUtcNow()))
        {
            _entries.TryRemove(key, out _);
            return Task.FromResult<CacheEntry?>(null);
        }

        return Task.FromResult<CacheEntry?>(entry.Snapshot());
    }

    public Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entry);

        if (_entries.TryGetValue(entry.Key, out var previous))
        {
            RemoveTagIndex(previous);
        }

        var snapshot = entry.Snapshot();
        _entries[entry.Key] = snapshot;
        foreach (var tag in snapshot.Tags)
        {
            var set = _tags.GetOrAdd(tag, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
            set[entry.Key] = 0;
        }

        return Task.CompletedTask;
    }

    public Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_entries.TryRemove(key, out var entry))
        {
            return Task.FromResult(false);
        }

        RemoveTagIndex(entry);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<string>> GetKeysByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_tags.TryGetValue(tag, out var set))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        return Task.FromResult<IReadOnlyList<string>>(set.Keys.ToArray());
    }

    public async Task<IReadOnlyList<string>> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        var keys = await GetKeysByTagAsync(tag, cancellationToken).ConfigureAwait(false);
        foreach (var key in keys)
        {
            await RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        }

        _tags.TryRemove(tag, out _);
        return keys;
    }

    public Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_entries.Count);
    }

    private void RemoveTagIndex(CacheEntry entry)
    {
        foreach (var tag in entry.Tags)
        {
            if (_tags.TryGetValue(tag, out var set))
            {
                set.TryRemove(entry.Key, out _);
            }
        }
    }
}
