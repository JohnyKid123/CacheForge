using CacheForge.Application.Caching;
using CacheForge.Domain;
using CacheForge.UnitTests.Helpers;

namespace CacheForge.UnitTests.Caching;

public sealed class XFetchCalculatorTests
{
    private static CacheEntry Entry(DateTimeOffset now, int remainingMs, long computeMs) => new()
    {
        Key = "hot",
        Payload = [1],
        CreatedAt = now.AddSeconds(-10),
        SoftExpiry = now.AddMilliseconds(remainingMs),
        HardExpiry = now.AddMilliseconds(remainingMs),
        ComputeDurationMs = computeMs
    };

    [Fact]
    public void ShouldRecompute_WhenExpired()
    {
        var now = DateTimeOffset.UtcNow;
        var calc = new XFetchCalculator(new FixedRandom(0.99));
        var entry = Entry(now, remainingMs: 0, computeMs: 10);
        Assert.True(calc.ShouldRecompute(entry, now, 1.0));
    }

    [Fact]
    public void ShouldNotRecompute_WhenComputeDurationIsZero()
    {
        var now = DateTimeOffset.UtcNow;
        var calc = new XFetchCalculator(new FixedRandom(0.0001));
        var entry = Entry(now, remainingMs: 5, computeMs: 0);
        Assert.False(calc.ShouldRecompute(entry, now, 1.0));
    }

    [Fact]
    public void ShouldRecompute_WhenWindowExceedsRemainingTtl()
    {
        var now = DateTimeOffset.UtcNow;
        // -ln(0.1) ~= 2.302, window = 100 * 1 * 2.302 ~= 230ms
        var calc = new XFetchCalculator(new FixedRandom(0.1));
        var entry = Entry(now, remainingMs: 50, computeMs: 100);
        Assert.True(calc.ShouldRecompute(entry, now, 1.0));
    }

    [Fact]
    public void ShouldNotRecompute_WhenRemainingTtlExceedsWindow()
    {
        var now = DateTimeOffset.UtcNow;
        // -ln(0.99) ~= 0.01005, window ~= 1ms
        var calc = new XFetchCalculator(new FixedRandom(0.99));
        var entry = Entry(now, remainingMs: 5_000, computeMs: 100);
        Assert.False(calc.ShouldRecompute(entry, now, 1.0));
    }

    [Fact]
    public void Beta_ScalesTheEarlyRefreshWindow()
    {
        var calc = new XFetchCalculator(new FixedRandom(0.5));
        var low = calc.ComputeWindowMs(100, 0.5, 0.5);
        var high = calc.ComputeWindowMs(100, 2.0, 0.5);
        Assert.True(high > low);
        Assert.Equal(low * 4, high, 5);
    }

    [Fact]
    public void ComputeWindow_IsZero_ForNonPositiveInputs()
    {
        var calc = new XFetchCalculator(new FixedRandom(0.5));
        Assert.Equal(0, calc.ComputeWindowMs(0, 1, 0.5));
        Assert.Equal(0, calc.ComputeWindowMs(10, 0, 0.5));
    }

    [Fact]
    public void SystemRandom_ReturnsValueInUnitInterval()
    {
        var random = new SystemCacheRandom();
        for (var i = 0; i < 50; i++)
        {
            var sample = random.NextUnitInterval();
            Assert.True(sample > 0);
            Assert.True(sample <= 1);
        }
    }
}
