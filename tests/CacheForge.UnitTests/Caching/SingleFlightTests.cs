using CacheForge.Application.Caching;
using CacheForge.Infrastructure.Metrics;

namespace CacheForge.UnitTests.Caching;

public sealed class SingleFlightTests
{
    [Fact]
    public async Task ConcurrentCallers_ShareSingleFactoryInvocation()
    {
        var metrics = new CacheMetrics();
        var flight = new SingleFlight<int>(metrics);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var invocations = 0;

        async Task<int> Factory(CancellationToken ct)
        {
            Interlocked.Increment(ref invocations);
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return 42;
        }

        var callers = Enumerable.Range(0, 50)
            .Select(_ => flight.RunAsync("same", Factory, CancellationToken.None))
            .ToArray();

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, invocations);
        release.TrySetResult();

        var results = await Task.WhenAll(callers);
        Assert.All(results, value => Assert.Equal(42, value));
        Assert.Equal(1, invocations);
        Assert.True(metrics.Snapshot(0, 0).CoalescedRequests >= 49);
    }

    [Fact]
    public async Task DifferentKeys_RunIndependently()
    {
        var flight = new SingleFlight<string>(new CacheMetrics());
        var a = flight.RunAsync("a", _ => Task.FromResult("A"), CancellationToken.None);
        var b = flight.RunAsync("b", _ => Task.FromResult("B"), CancellationToken.None);
        Assert.Equal("A", await a);
        Assert.Equal("B", await b);
    }

    [Fact]
    public async Task FactoryFailure_PropagatesToWaiters()
    {
        var metrics = new CacheMetrics();
        var flight = new SingleFlight<int>(metrics);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<int> Factory(CancellationToken ct)
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            throw new InvalidOperationException("origin down");
        }

        var first = flight.RunAsync("k", Factory, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = flight.RunAsync("k", Factory, CancellationToken.None);
        release.TrySetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
    }

    [Fact]
    public async Task AfterCompletion_SubsequentCall_InvokesFactoryAgain()
    {
        var flight = new SingleFlight<int>(new CacheMetrics());
        var invocations = 0;
        Task<int> Factory(CancellationToken _)
        {
            Interlocked.Increment(ref invocations);
            return Task.FromResult(invocations);
        }

        Assert.Equal(1, await flight.RunAsync("k", Factory, CancellationToken.None));
        Assert.Equal(2, await flight.RunAsync("k", Factory, CancellationToken.None));
    }
}
