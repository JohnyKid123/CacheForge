using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace CacheForge.IntegrationTests;

public sealed class CacheApiTests : IClassFixture<CacheForgeApiFactory>
{
    private readonly HttpClient _client;

    public CacheApiTests(CacheForgeApiFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Health_ReturnsHealthy()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("healthy", json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Swagger_AndRootRedirect_AreAvailable()
    {
        var swagger = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        var root = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
    }

    [Fact]
    public async Task PutGetDelete_RoundTrip()
    {
        var key = Unique("roundtrip");
        var put = await _client.PutAsJsonAsync($"/api/cache/{key}", new
        {
            value = new { name = "cacheforge", n = 7 },
            ttlSeconds = 60,
            staleTtlSeconds = 10,
            tags = new[] { "tenant:42" }
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var get = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("L1", get.Headers.GetValues("X-Cache-Tier").Single());
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(key, body.GetProperty("key").GetString());
        Assert.Equal("cacheforge", body.GetProperty("value").GetProperty("name").GetString());

        var delete = await _client.DeleteAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var missing = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("MISS", missing.Headers.GetValues("X-Cache-Tier").Single());
    }

    [Fact]
    public async Task Get_MissingKey_ReturnsProblemDetails()
    {
        var response = await _client.GetAsync($"/api/cache/{Unique("missing")}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Put_InvalidPayload_ReturnsBadRequest()
    {
        var response = await _client.PutAsJsonAsync($"/api/cache/{Unique("bad")}", new { ttlSeconds = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Put_NonPositiveTtl_ReturnsBadRequest()
    {
        var response = await _client.PutAsJsonAsync($"/api/cache/{Unique("ttl")}", new
        {
            value = 1,
            ttlSeconds = 0
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_MissingKey_ReturnsNotFound()
    {
        var response = await _client.DeleteAsync($"/api/cache/{Unique("gone")}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Fetch_PopulatesCache_ThenGetIsL1()
    {
        var key = Unique("fetch");
        var fetch = await _client.PostAsJsonAsync($"/api/cache/{key}/fetch", new
        {
            originLatencyMs = 5,
            ttlSeconds = 30,
            staleTtlSeconds = 10,
            tags = new[] { "demo" }
        });
        Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
        Assert.Equal("ORIGIN", fetch.Headers.GetValues("X-Cache-Tier").Single());

        var get = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("L1", get.Headers.GetValues("X-Cache-Tier").Single());
    }

    [Fact]
    public async Task Fetch_ConcurrentCallers_CoalesceToSingleOrigin()
    {
        var key = Unique("stampede");
        var payload = new { originLatencyMs = 150, ttlSeconds = 30, staleTtlSeconds = 5 };
        var tasks = Enumerable.Range(0, 50)
            .Select(_ => _client.PostAsJsonAsync($"/api/cache/{key}/fetch", payload))
            .ToArray();
        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var statsResponse = await _client.GetAsync("/api/stats");
        var stats = await statsResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stats.GetProperty("coalesced_requests").GetInt64() >= 1);
        Assert.True(stats.GetProperty("origin_fetches").GetInt64() >= 1);
    }

    [Fact]
    public async Task TagInvalidation_RemovesTaggedKeys()
    {
        var tag = "product:" + Guid.NewGuid().ToString("N")[..8];
        var a = Unique("tag-a");
        var b = Unique("tag-b");
        var c = Unique("tag-c");

        await Put(a, tag);
        await Put(b, tag);
        await Put(c, "other");

        var invalidate = await _client.PostAsync($"/api/tags/{tag}/invalidate", null);
        Assert.Equal(HttpStatusCode.OK, invalidate.StatusCode);
        var body = await invalidate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, body.GetProperty("invalidated").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/cache/{a}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/cache/{b}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/cache/{c}")).StatusCode);
    }

    [Fact]
    public async Task Stats_And_Metrics_ExposeRequiredCounters()
    {
        var key = Unique("stats");
        await Put(key, "metrics");
        await _client.GetAsync($"/api/cache/{key}");
        await _client.GetAsync($"/api/cache/{Unique("miss")}");

        var statsResponse = await _client.GetAsync("/api/stats");
        Assert.Equal(HttpStatusCode.OK, statsResponse.StatusCode);
        var stats = await statsResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(stats.GetProperty("hits_l1").GetInt64() >= 1);
        Assert.True(stats.TryGetProperty("hits_l2", out _));
        Assert.True(stats.GetProperty("misses").GetInt64() >= 1);
        Assert.True(stats.TryGetProperty("hit_ratio", out _));

        var metrics = await _client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
        var text = await metrics.Content.ReadAsStringAsync();
        Assert.Contains("cacheforge_hits_l1", text);
        Assert.Contains("cacheforge_hits_l2", text);
        Assert.Contains("cacheforge_misses", text);
        Assert.Contains("cacheforge_coalesced_requests", text);
        Assert.Contains("cacheforge_stale_serves", text);
        Assert.Contains("cacheforge_evictions", text);
        Assert.Contains("cacheforge_invalidations", text);
        Assert.Contains("cacheforge_hit_ratio", text);
    }

    [Fact]
    public async Task SseStream_ReceivesInvalidationEvent()
    {
        var key = Unique("sse");
        await Put(key, "sse-tag");

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/stream/invalidations");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var connected = await ReadUntilAsync(reader, "connected", TimeSpan.FromSeconds(5));
        Assert.Contains("connected", connected);

        var invalidateTask = _client.PostAsync("/api/tags/sse-tag/invalidate", null);
        var payload = await ReadUntilAsync(reader, "invalidation", TimeSpan.FromSeconds(5));
        Assert.Contains("event: invalidation", payload);
        Assert.Contains("sse-tag", payload);
        Assert.Equal(HttpStatusCode.OK, (await invalidateTask).StatusCode);
    }

    [Fact]
    public async Task StaleEntry_ReturnsStaleTier()
    {
        var key = Unique("stale");
        var put = await _client.PutAsJsonAsync($"/api/cache/{key}", new
        {
            value = new { stale = true },
            ttlSeconds = 1,
            staleTtlSeconds = 8
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        await Task.Delay(1200);
        var get = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("STALE", get.Headers.GetValues("X-Cache-Tier").Single());
    }

    [Fact]
    public async Task HardExpiry_ReturnsMiss()
    {
        var key = Unique("expire");
        await _client.PutAsJsonAsync($"/api/cache/{key}", new
        {
            value = new { ttl = 1 },
            ttlSeconds = 1,
            staleTtlSeconds = 0
        });
        await Task.Delay(1200);
        var get = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal("MISS", get.Headers.GetValues("X-Cache-Tier").Single());
    }

    [Fact]
    public async Task Fetch_Swr_ServesStaleThenRefreshes()
    {
        var key = Unique("swr");
        var fetchBody = new { originLatencyMs = 10, ttlSeconds = 1, staleTtlSeconds = 8 };
        var first = await _client.PostAsJsonAsync($"/api/cache/{key}/fetch", fetchBody);
        Assert.Equal("ORIGIN", first.Headers.GetValues("X-Cache-Tier").Single());

        await Task.Delay(1200);
        var stale = await _client.PostAsJsonAsync($"/api/cache/{key}/fetch", fetchBody);
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.Equal("STALE", stale.Headers.GetValues("X-Cache-Tier").Single());

        await Task.Delay(400);
        var refreshed = await _client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal("L1", refreshed.Headers.GetValues("X-Cache-Tier").Single());
    }

    private async Task Put(string key, string tag)
    {
        var response = await _client.PutAsJsonAsync($"/api/cache/{key}", new
        {
            value = new { key },
            ttlSeconds = 60,
            tags = new[] { tag }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static async Task<string> ReadUntilAsync(StreamReader reader, string needle, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buffer = new StringBuilder();
        var chunk = new char[256];
        while (!cts.IsCancellationRequested)
        {
            var readTask = reader.ReadAsync(chunk, cts.Token).AsTask();
            var read = await readTask;
            if (read == 0)
            {
                break;
            }

            buffer.Append(chunk, 0, read);
            if (buffer.ToString().Contains(needle, StringComparison.Ordinal))
            {
                return buffer.ToString();
            }
        }

        throw new TimeoutException($"Did not observe '{needle}'. Received: {buffer}");
    }
}
