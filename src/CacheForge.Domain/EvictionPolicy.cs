namespace CacheForge.Domain;

/// <summary>
/// L1 eviction strategy. Both policies are implemented in O(1) time.
/// </summary>
public enum EvictionPolicy
{
    LRU = 0,
    LFU = 1
}
