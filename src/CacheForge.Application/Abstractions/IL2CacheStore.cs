using CacheForge.Domain;

namespace CacheForge.Application.Abstractions;

/// <summary>
/// Pluggable L2 backing store. SQLite is the zero-config default; Redis is optional.
/// </summary>
public interface IL2CacheStore
{
    Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default);

    Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetKeysByTagAsync(string tag, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default);

    Task<int> CountAsync(CancellationToken cancellationToken = default);
}
