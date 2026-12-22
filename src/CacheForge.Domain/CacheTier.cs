namespace CacheForge.Domain;

/// <summary>
/// Where a cache lookup was satisfied.
/// </summary>
public enum CacheTier
{
    L1 = 0,
    L2 = 1,
    Origin = 2,
    Stale = 3,
    Miss = 4
}
