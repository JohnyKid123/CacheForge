using CacheForge.Domain;

namespace CacheForge.Application.Abstractions;

public interface IL1Cache
{
    int Count { get; }

    long CurrentBytes { get; }

    bool TryGet(string key, out CacheEntry? entry);

    void Set(CacheEntry entry);

    bool Remove(string key);

    IReadOnlyList<string> RemoveByTag(string tag);

    bool Contains(string key);

    void Clear();
}
