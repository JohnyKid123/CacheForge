using CacheForge.Domain;

namespace CacheForge.Application.Abstractions;

public interface IInvalidationBroadcaster
{
    Task PublishAsync(InvalidationEvent invalidationEvent, CancellationToken cancellationToken = default);

    IAsyncEnumerable<InvalidationEvent> SubscribeAsync(CancellationToken cancellationToken);
}
