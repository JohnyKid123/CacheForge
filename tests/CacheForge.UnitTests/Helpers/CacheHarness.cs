using CacheForge.Application;
using CacheForge.Application.Abstractions;
using CacheForge.Application.Caching;
using CacheForge.Domain;
using CacheForge.Infrastructure.Invalidation;
using CacheForge.Infrastructure.Metrics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace CacheForge.UnitTests.Helpers;

internal sealed class FixedRandom : ICacheRandom
{
    private readonly double _value;

    public FixedRandom(double value) => _value = value;

    public double NextUnitInterval() => _value;
}

internal sealed class ControllableOrigin : IOriginFetcher
{
    private long _invocations;
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _latencyMs;
    private readonly bool _blockUntilReleased;
    private readonly Exception? _failure;

    public ControllableOrigin(int latencyMs = 0, bool blockUntilReleased = false, Exception? failure = null)
    {
        _latencyMs = latencyMs;
        _blockUntilReleased = blockUntilReleased;
        _failure = failure;
    }

    public long InvocationCount => Interlocked.Read(ref _invocations);

    public Task Entered => _entered.Task;

    public void Release() => _release.TrySetResult();

    public long GetInvocationCount(string key) => InvocationCount;

    public async Task<OriginFetchResult> FetchAsync(OriginFetchRequest request, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _invocations);
        _entered.TrySetResult();

        if (_blockUntilReleased)
        {
            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_latencyMs > 0)
        {
            await Task.Delay(_latencyMs, cancellationToken).ConfigureAwait(false);
        }

        if (_failure is not null)
        {
            throw _failure;
        }

        var payload = request.PayloadOverride ?? SimulatedOriginFetcher.Utf8($"{{\"key\":\"{request.Key}\",\"n\":{InvocationCount}}}");
        return new OriginFetchResult
        {
            Payload = payload,
            ContentType = "application/json",
            ComputeDurationMs = Math.Max(_latencyMs, 1)
        };
    }
}

internal sealed class CacheHarness : IDisposable
{
    public FakeTimeProvider Clock { get; }

    public BoundedMemoryCache L1 { get; }

    public InMemoryL2CacheStore L2 { get; }

    public CacheMetrics Metrics { get; }

    public InvalidationBroadcaster Broadcaster { get; }

    public IOriginFetcher Origin { get; }

    public MultiTierCacheService Cache { get; }

    public CacheHarness(
        int maxEntries = 128,
        long maxBytes = 1_000_000,
        EvictionPolicy policy = EvictionPolicy.LRU,
        IOriginFetcher? origin = null,
        ICacheRandom? random = null,
        double beta = 1.0,
        DateTimeOffset? start = null)
    {
        Clock = new FakeTimeProvider(start ?? DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        Metrics = new CacheMetrics();
        L1 = new BoundedMemoryCache(maxEntries, maxBytes, policy, _ => Metrics.RecordEviction());
        L2 = new InMemoryL2CacheStore(Clock);
        Broadcaster = new InvalidationBroadcaster(NullLogger<InvalidationBroadcaster>.Instance);
        Origin = origin ?? new SimulatedOriginFetcher();
        var options = Options.Create(new CacheForgeOptions
        {
            XFetch = new XFetchOptions { Beta = beta }
        });
        Cache = new MultiTierCacheService(
            L1,
            L2,
            Metrics,
            Broadcaster,
            Origin,
            new XFetchCalculator(random ?? new FixedRandom(0.99)),
            Clock,
            options,
            NullLogger<MultiTierCacheService>.Instance);
    }

    public static byte[] Json(string json) => SimulatedOriginFetcher.Utf8(json);

    public void Dispose()
    {
        Broadcaster.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
