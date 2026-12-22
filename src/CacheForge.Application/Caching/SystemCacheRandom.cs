using CacheForge.Application.Abstractions;

namespace CacheForge.Application.Caching;

public sealed class SystemCacheRandom : ICacheRandom
{
    public double NextUnitInterval()
    {
        // Random.Shared.NextDouble() returns [0, 1). Map 0 to a tiny positive value.
        var sample = Random.Shared.NextDouble();
        return sample <= 0 ? double.Epsilon : sample;
    }
}
