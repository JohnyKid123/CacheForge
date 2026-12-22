using CacheForge.Application.Abstractions;
using CacheForge.Domain;

namespace CacheForge.Application.Caching;

/// <summary>
/// Probabilistic early expiration (XFetch):
/// refresh when remainingTtl &lt;= computeDuration * beta * -ln(rand).
/// </summary>
public sealed class XFetchCalculator
{
    private readonly ICacheRandom _random;

    public XFetchCalculator(ICacheRandom random)
    {
        _random = random;
    }

    public bool ShouldRecompute(CacheEntry entry, DateTimeOffset now, double beta)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.IsExpired(now))
        {
            return true;
        }

        if (entry.ComputeDurationMs <= 0 || beta <= 0)
        {
            return false;
        }

        var remainingMs = (entry.HardExpiry - now).TotalMilliseconds;
        if (remainingMs <= 0)
        {
            return true;
        }

        var sample = _random.NextUnitInterval();
        if (sample <= 0)
        {
            sample = double.Epsilon;
        }
        else if (sample > 1)
        {
            sample = 1;
        }

        var windowMs = entry.ComputeDurationMs * beta * -Math.Log(sample);
        return remainingMs <= windowMs;
    }

    public double ComputeWindowMs(long computeDurationMs, double beta, double sample)
    {
        if (computeDurationMs <= 0 || beta <= 0)
        {
            return 0;
        }

        if (sample <= 0)
        {
            sample = double.Epsilon;
        }
        else if (sample > 1)
        {
            sample = 1;
        }

        return computeDurationMs * beta * -Math.Log(sample);
    }
}
