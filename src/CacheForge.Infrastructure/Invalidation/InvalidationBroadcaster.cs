using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using CacheForge.Application.Abstractions;
using CacheForge.Domain;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace CacheForge.Infrastructure.Invalidation;

public sealed class InvalidationBroadcaster : IInvalidationBroadcaster, IAsyncDisposable
{
    public const string RedisChannel = "cacheforge:invalidations";

    private readonly ConcurrentDictionary<Guid, Channel<InvalidationEvent>> _subscribers = new();
    private readonly ILogger<InvalidationBroadcaster> _logger;
    private readonly IConnectionMultiplexer? _redis;
    private readonly ChannelMessageQueue? _redisQueue;

    public InvalidationBroadcaster(
        ILogger<InvalidationBroadcaster> logger,
        IConnectionMultiplexer? redis = null)
    {
        _logger = logger;
        _redis = redis;
        if (_redis is not null)
        {
            _redisQueue = _redis.GetSubscriber().Subscribe(RedisChannel.ToRedisChannel());
            _redisQueue.OnMessage(OnRedisMessage);
        }
    }

    public async Task PublishAsync(InvalidationEvent invalidationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invalidationEvent);

        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryWrite(invalidationEvent);
        }

        if (_redis is not null)
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(invalidationEvent);
            await _redis.GetSubscriber()
                .PublishAsync(RedisChannel.ToRedisChannel(), payload)
                .ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    public async IAsyncEnumerable<InvalidationEvent> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<InvalidationEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _subscribers[id] = channel;

        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_redisQueue is not null)
        {
            await _redisQueue.UnsubscribeAsync().ConfigureAwait(false);
        }

        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryComplete();
        }

        _subscribers.Clear();
    }

    private void OnRedisMessage(ChannelMessage message)
    {
        try
        {
            var json = message.Message.ToString();
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var evt = System.Text.Json.JsonSerializer.Deserialize<InvalidationEvent>(json);
            if (evt is null)
            {
                return;
            }

            foreach (var subscriber in _subscribers.Values)
            {
                subscriber.Writer.TryWrite(evt);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to process Redis invalidation message");
        }
    }
}

internal static class RedisChannelExtensions
{
    public static RedisChannel ToRedisChannel(this string name) => RedisChannel.Literal(name);
}
