using System.Text.Json;
using CacheForge.Application.Abstractions;
using CacheForge.Domain;
using CacheForge.Infrastructure.Serialization;
using StackExchange.Redis;

namespace CacheForge.Infrastructure.Storage;

public sealed class RedisL2CacheStore : IL2CacheStore
{
    private readonly IDatabase _db;
    private readonly string _prefix;
    private readonly TimeProvider _clock;

    public RedisL2CacheStore(IConnectionMultiplexer multiplexer, string keyPrefix, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(multiplexer);
        _db = multiplexer.GetDatabase();
        _prefix = string.IsNullOrWhiteSpace(keyPrefix) ? "cacheforge:" : keyPrefix;
        _clock = clock;
    }

    public async Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await _db.StringGetAsync(EntryKey(key)).ConfigureAwait(false);
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        var document = JsonSerializer.Deserialize<CacheEntryDocument>(value.ToString());
        if (document is null)
        {
            return null;
        }

        var entry = document.ToEntry();
        if (entry.IsExpired(_clock.GetUtcNow()))
        {
            await RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return null;
        }

        return entry;
    }

    public async Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        var existing = await GetAsync(entry.Key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            await RemoveTagIndexAsync(existing).ConfigureAwait(false);
        }

        var ttl = entry.HardExpiry - _clock.GetUtcNow();
        if (ttl <= TimeSpan.Zero)
        {
            await RemoveAsync(entry.Key, cancellationToken).ConfigureAwait(false);
            return;
        }

        var json = JsonSerializer.Serialize(CacheEntryDocument.FromEntry(entry));
        var transaction = _db.CreateTransaction();
        _ = transaction.StringSetAsync(EntryKey(entry.Key), json, ttl);
        _ = transaction.KeyDeleteAsync(TagsForKey(entry.Key));
        foreach (var tag in entry.Tags)
        {
            _ = transaction.SetAddAsync(TagKey(tag), entry.Key);
            _ = transaction.SetAddAsync(TagsForKey(entry.Key), tag);
        }

        await transaction.ExecuteAsync().ConfigureAwait(false);
    }

    public async Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var existing = await GetWithoutExpiryCheckAsync(key).ConfigureAwait(false);
        var deleted = await _db.KeyDeleteAsync(EntryKey(key)).ConfigureAwait(false);
        if (existing is not null)
        {
            await RemoveTagIndexAsync(existing).ConfigureAwait(false);
        }

        await _db.KeyDeleteAsync(TagsForKey(key)).ConfigureAwait(false);
        return deleted;
    }

    public async Task<IReadOnlyList<string>> GetKeysByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var members = await _db.SetMembersAsync(TagKey(tag)).ConfigureAwait(false);
        return members.Select(static m => m.ToString()).Where(static s => !string.IsNullOrEmpty(s)).ToArray();
    }

    public async Task<IReadOnlyList<string>> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        var keys = await GetKeysByTagAsync(tag, cancellationToken).ConfigureAwait(false);
        foreach (var key in keys)
        {
            await RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        }

        await _db.KeyDeleteAsync(TagKey(tag)).ConfigureAwait(false);
        return keys;
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var endpoints = _db.Multiplexer.GetEndPoints();
        var count = 0;
        foreach (var endpoint in endpoints)
        {
            var server = _db.Multiplexer.GetServer(endpoint);
            await foreach (var _ in server.KeysAsync(pattern: EntryKey("*")).WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                count++;
            }
        }

        return count;
    }

    private async Task<CacheEntry?> GetWithoutExpiryCheckAsync(string key)
    {
        var value = await _db.StringGetAsync(EntryKey(key)).ConfigureAwait(false);
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        var document = JsonSerializer.Deserialize<CacheEntryDocument>(value.ToString());
        return document?.ToEntry();
    }

    private async Task RemoveTagIndexAsync(CacheEntry entry)
    {
        foreach (var tag in entry.Tags)
        {
            await _db.SetRemoveAsync(TagKey(tag), entry.Key).ConfigureAwait(false);
        }
    }

    private string EntryKey(string key) => $"{_prefix}entry:{key}";

    private string TagKey(string tag) => $"{_prefix}tag:{tag}";

    private string TagsForKey(string key) => $"{_prefix}keys:{key}:tags";
}
