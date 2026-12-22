using System.Collections.Concurrent;
using CacheForge.Application.Abstractions;
using CacheForge.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CacheForge.Application.Caching;

public sealed class MultiTierCacheService : ICacheService
{
    private readonly IL1Cache _l1;
    private readonly IL2CacheStore _l2;
    private readonly ICacheMetrics _metrics;
    private readonly IInvalidationBroadcaster _broadcaster;
    private readonly IOriginFetcher _origin;
    private readonly XFetchCalculator _xfetch;
    private readonly TimeProvider _clock;
    private readonly CacheForgeOptions _options;
    private readonly ILogger<MultiTierCacheService> _logger;
    private readonly SingleFlight<CacheEntry> _singleFlight;
    private readonly ConcurrentDictionary<string, FetchRecipe> _recipes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _refreshing = new(StringComparer.Ordinal);

    public MultiTierCacheService(
        IL1Cache l1,
        IL2CacheStore l2,
        ICacheMetrics metrics,
        IInvalidationBroadcaster broadcaster,
        IOriginFetcher origin,
        XFetchCalculator xfetch,
        TimeProvider clock,
        IOptions<CacheForgeOptions> options,
        ILogger<MultiTierCacheService> logger)
    {
        _l1 = l1;
        _l2 = l2;
        _metrics = metrics;
        _broadcaster = broadcaster;
        _origin = origin;
        _xfetch = xfetch;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        _singleFlight = new SingleFlight<CacheEntry>(metrics);
    }

    public async Task SetAsync(string key, CacheSetRequest request, CancellationToken cancellationToken = default)
    {
        CacheKeyValidator.ValidateKey(key);
        ArgumentNullException.ThrowIfNull(request);
        CacheKeyValidator.ValidateTtl(request.TtlSeconds, request.StaleTtlSeconds);

        if (request.Payload.Length == 0)
        {
            throw new CacheValidationException("Payload is required.");
        }

        var tags = CacheKeyValidator.NormalizeTags(request.Tags);
        var now = _clock.GetUtcNow();
        var entry = new CacheEntry
        {
            Key = key,
            Payload = request.Payload,
            ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? "application/json" : request.ContentType,
            Tags = tags,
            CreatedAt = now,
            SoftExpiry = now.AddSeconds(request.TtlSeconds),
            HardExpiry = now.AddSeconds(request.TtlSeconds + request.StaleTtlSeconds),
            ComputeDurationMs = request.ComputeDurationMs,
            AccessCount = 0,
            LastAccessedAt = now
        };

        _recipes.TryRemove(key, out _);
        await StoreAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CacheLookupResult> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        CacheKeyValidator.ValidateKey(key);

        var lookup = await LookupAsync(key, cancellationToken).ConfigureAwait(false);
        if (!lookup.Found || lookup.Entry is null)
        {
            _metrics.RecordMiss();
            return CacheLookupResult.Miss();
        }

        var now = _clock.GetUtcNow();
        var entry = lookup.Entry;
        var beta = _options.XFetch.Beta;

        if (entry.IsStale(now))
        {
            _metrics.RecordStaleServe();
            TriggerBackgroundRefresh(key);
            return new CacheLookupResult
            {
                Found = true,
                Entry = entry,
                Tier = CacheTier.Stale,
                ServedStale = true
            };
        }

        if (_recipes.ContainsKey(key) && _xfetch.ShouldRecompute(entry, now, beta))
        {
            _metrics.RecordEarlyRefresh();
            TriggerBackgroundRefresh(key);
        }

        if (lookup.Tier == CacheTier.L1)
        {
            _metrics.RecordL1Hit();
        }
        else
        {
            _metrics.RecordL2Hit();
        }

        return lookup;
    }

    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        CacheKeyValidator.ValidateKey(key);

        var removedL1 = _l1.Remove(key);
        var removedL2 = await _l2.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
        _recipes.TryRemove(key, out _);

        if (removedL1 || removedL2)
        {
            _metrics.RecordInvalidation();
            await _broadcaster.PublishAsync(
                new InvalidationEvent
                {
                    Type = "key",
                    Key = key,
                    Keys = [key],
                    Timestamp = _clock.GetUtcNow()
                },
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public async Task<CacheLookupResult> FetchAsync(string key, CacheFetchRequest request, CancellationToken cancellationToken = default)
    {
        CacheKeyValidator.ValidateKey(key);
        ArgumentNullException.ThrowIfNull(request);
        CacheKeyValidator.ValidateTtl(request.TtlSeconds, request.StaleTtlSeconds);

        var tags = CacheKeyValidator.NormalizeTags(request.Tags);
        var recipe = new FetchRecipe(
            request.OriginLatencyMs,
            request.TtlSeconds,
            request.StaleTtlSeconds,
            tags,
            request.Beta ?? _options.XFetch.Beta,
            request.PayloadOverride,
            request.ContentType);
        _recipes[key] = recipe;

        var lookup = await LookupAsync(key, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();

        if (lookup.Found && lookup.Entry is not null)
        {
            var entry = lookup.Entry;
            if (entry.IsStale(now))
            {
                _metrics.RecordStaleServe();
                TriggerBackgroundRefresh(key);
                return new CacheLookupResult
                {
                    Found = true,
                    Entry = entry,
                    Tier = CacheTier.Stale,
                    ServedStale = true
                };
            }

            if (entry.IsFresh(now) && !_xfetch.ShouldRecompute(entry, now, recipe.Beta))
            {
                if (lookup.Tier == CacheTier.L1)
                {
                    _metrics.RecordL1Hit();
                }
                else
                {
                    _metrics.RecordL2Hit();
                }

                return lookup;
            }

            if (entry.IsFresh(now))
            {
                _metrics.RecordEarlyRefresh();
            }
        }
        else
        {
            _metrics.RecordMiss();
        }

        var fetched = await _singleFlight.RunAsync(
            key,
            ct => FetchFromOriginAndStoreAsync(key, recipe, ct),
            cancellationToken).ConfigureAwait(false);

        return new CacheLookupResult
        {
            Found = true,
            Entry = fetched,
            Tier = CacheTier.Origin
        };
    }

    public async Task<int> InvalidateTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            throw new CacheValidationException("Tag is required.");
        }

        tag = tag.Trim();
        var l1Keys = _l1.RemoveByTag(tag);
        var l2Keys = await _l2.RemoveByTagAsync(tag, cancellationToken).ConfigureAwait(false);

        var keys = l1Keys.Concat(l2Keys).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var key in keys)
        {
            _l1.Remove(key);
            _recipes.TryRemove(key, out _);
        }

        if (keys.Length > 0)
        {
            _metrics.RecordInvalidation(keys.Length);
        }

        await _broadcaster.PublishAsync(
            new InvalidationEvent
            {
                Type = "tag",
                Tag = tag,
                Keys = keys,
                Timestamp = _clock.GetUtcNow()
            },
            cancellationToken).ConfigureAwait(false);

        return keys.Length;
    }

    public CacheStats GetStats() => _metrics.Snapshot(_l1.Count, _l1.CurrentBytes);

    private async Task<CacheLookupResult> LookupAsync(string key, CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();

        if (_l1.TryGet(key, out var l1Entry) && l1Entry is not null)
        {
            if (l1Entry.IsExpired(now))
            {
                _l1.Remove(key);
                await _l2.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return new CacheLookupResult
                {
                    Found = true,
                    Entry = l1Entry,
                    Tier = CacheTier.L1
                };
            }
        }

        var l2Entry = await _l2.GetAsync(key, cancellationToken).ConfigureAwait(false);
        if (l2Entry is null)
        {
            return CacheLookupResult.Miss();
        }

        if (l2Entry.IsExpired(now))
        {
            await _l2.RemoveAsync(key, cancellationToken).ConfigureAwait(false);
            return CacheLookupResult.Miss();
        }

        _l1.Set(l2Entry);
        return new CacheLookupResult
        {
            Found = true,
            Entry = l2Entry.Snapshot(),
            Tier = CacheTier.L2
        };
    }

    private async Task StoreAsync(CacheEntry entry, CancellationToken cancellationToken)
    {
        _l1.Set(entry);
        await _l2.SetAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CacheEntry> FetchFromOriginAndStoreAsync(string key, FetchRecipe recipe, CancellationToken cancellationToken)
    {
        _metrics.RecordOriginFetch();
        var origin = await _origin.FetchAsync(
            new OriginFetchRequest
            {
                Key = key,
                LatencyMs = recipe.OriginLatencyMs,
                PayloadOverride = recipe.PayloadOverride,
                ContentType = recipe.ContentType
            },
            cancellationToken).ConfigureAwait(false);

        var now = _clock.GetUtcNow();
        var entry = new CacheEntry
        {
            Key = key,
            Payload = origin.Payload,
            ContentType = origin.ContentType,
            Tags = recipe.Tags,
            CreatedAt = now,
            SoftExpiry = now.AddSeconds(recipe.TtlSeconds),
            HardExpiry = now.AddSeconds(recipe.TtlSeconds + recipe.StaleTtlSeconds),
            ComputeDurationMs = origin.ComputeDurationMs,
            AccessCount = 0,
            LastAccessedAt = now
        };

        await StoreAsync(entry, cancellationToken).ConfigureAwait(false);
        return entry.Snapshot();
    }

    private void TriggerBackgroundRefresh(string key)
    {
        if (!_recipes.TryGetValue(key, out var recipe))
        {
            return;
        }

        if (!_refreshing.TryAdd(key, 0))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _singleFlight.RunAsync(
                    key,
                    ct => FetchFromOriginAndStoreAsync(key, recipe, ct),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background refresh failed for cache key {Key}", key);
            }
            finally
            {
                _refreshing.TryRemove(key, out _);
            }
        });
    }

    private sealed record FetchRecipe(
        int OriginLatencyMs,
        int TtlSeconds,
        int StaleTtlSeconds,
        IReadOnlyList<string> Tags,
        double Beta,
        byte[]? PayloadOverride,
        string ContentType);
}
