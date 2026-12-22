using System.Text;
using System.Text.Json;
using CacheForge.Api.Contracts;
using CacheForge.Application;
using CacheForge.Application.Abstractions;
using CacheForge.Application.Caching;
using CacheForge.Domain;
using CacheForge.Infrastructure;
using CacheForge.Infrastructure.Metrics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddCacheForgeInfrastructure(builder.Configuration);
builder.Services.AddCacheForgeApplication(builder.Configuration);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "CacheForge API",
        Version = "v1",
        Description = "Multi-tier cache and stampede-protection proxy with L1 LRU/LFU, L2 SQLite/Redis, single-flight coalescing, SWR, XFetch, and tag invalidation."
    });
});

var app = builder.Build();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var exception = feature?.Error;
        var status = exception is CacheValidationException
            ? StatusCodes.Status400BadRequest
            : StatusCodes.Status500InternalServerError;

        context.Response.StatusCode = status;
        await Results.Problem(
            title: status == StatusCodes.Status400BadRequest ? "Invalid cache request" : "Unexpected error",
            detail: exception?.Message,
            statusCode: status).ExecuteAsync(context);
    });
});

app.UseSwagger();
app.UseSwaggerUI();

app.MapGet("/", () => Results.Redirect("/swagger"));

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "CacheForge" }))
    .WithName("Health")
    .WithTags("Operations");

app.MapGet("/metrics", (ICacheService cache) =>
    {
        var payload = PrometheusFormatter.Format(cache.GetStats());
        return Results.Text(payload, "text/plain; version=0.0.4");
    })
    .WithName("PrometheusMetrics")
    .WithTags("Operations");

app.MapGet("/api/stats", (ICacheService cache) =>
    {
        var stats = cache.GetStats();
        return Results.Ok(ToStatsDto(stats));
    })
    .WithName("GetStats")
    .WithTags("Operations");

app.MapPut("/api/cache/{key}", async (
        string key,
        CacheSetRequestDto body,
        ICacheService cache,
        IOptions<CacheForgeOptions> options,
        CancellationToken ct) =>
    {
        if (body.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new CacheValidationException("value is required.");
        }

        var defaults = options.Value;
        var payload = Encoding.UTF8.GetBytes(body.Value.GetRawText());
        await cache.SetAsync(
            key,
            new CacheSetRequest
            {
                Payload = payload,
                ContentType = string.IsNullOrWhiteSpace(body.ContentType) ? "application/json" : body.ContentType,
                TtlSeconds = body.TtlSeconds ?? defaults.DefaultTtlSeconds,
                StaleTtlSeconds = body.StaleTtlSeconds ?? defaults.DefaultStaleTtlSeconds,
                Tags = body.Tags ?? []
            },
            ct);

        var lookup = await cache.GetAsync(key, ct);
        return Results.Ok(ToEntryDto(lookup));
    })
    .WithName("SetCacheEntry")
    .WithTags("Cache");

app.MapGet("/api/cache/{key}", async (string key, HttpContext http, ICacheService cache, CancellationToken ct) =>
    {
        var lookup = await cache.GetAsync(key, ct);
        http.Response.Headers["X-Cache-Tier"] = ToTierHeader(lookup.Tier);
        if (!lookup.Found || lookup.Entry is null)
        {
            return Results.Problem(
                title: "Cache miss",
                detail: $"No live entry exists for key '{key}'.",
                statusCode: StatusCodes.Status404NotFound);
        }

        return Results.Ok(ToEntryDto(lookup));
    })
    .WithName("GetCacheEntry")
    .WithTags("Cache");

app.MapDelete("/api/cache/{key}", async (string key, ICacheService cache, CancellationToken ct) =>
    {
        var removed = await cache.DeleteAsync(key, ct);
        return removed ? Results.NoContent() : Results.Problem(
            title: "Cache miss",
            detail: $"No entry exists for key '{key}'.",
            statusCode: StatusCodes.Status404NotFound);
    })
    .WithName("DeleteCacheEntry")
    .WithTags("Cache");

app.MapPost("/api/cache/{key}/fetch", async (
        string key,
        CacheFetchRequestDto? body,
        HttpContext http,
        ICacheService cache,
        CancellationToken ct) =>
    {
        body ??= new CacheFetchRequestDto();
        byte[]? payloadOverride = null;
        if (body.Payload is { } payload && payload.ValueKind is not JsonValueKind.Undefined and not JsonValueKind.Null)
        {
            payloadOverride = Encoding.UTF8.GetBytes(payload.GetRawText());
        }

        var lookup = await cache.FetchAsync(
            key,
            new CacheFetchRequest
            {
                OriginLatencyMs = body.OriginLatencyMs ?? 25,
                TtlSeconds = body.TtlSeconds ?? 30,
                StaleTtlSeconds = body.StaleTtlSeconds ?? 15,
                Tags = body.Tags ?? [],
                Beta = body.Beta,
                PayloadOverride = payloadOverride
            },
            ct);

        http.Response.Headers["X-Cache-Tier"] = ToTierHeader(lookup.Tier);
        return Results.Ok(ToEntryDto(lookup));
    })
    .WithName("FetchCacheEntry")
    .WithTags("Cache");

app.MapPost("/api/tags/{tag}/invalidate", async (string tag, ICacheService cache, CancellationToken ct) =>
    {
        var count = await cache.InvalidateTagAsync(tag, ct);
        return Results.Ok(new { tag, invalidated = count });
    })
    .WithName("InvalidateTag")
    .WithTags("Tags");

app.MapGet("/api/stream/invalidations", async (HttpContext http, IInvalidationBroadcaster broadcaster, CancellationToken ct) =>
    {
        http.Response.Headers.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers.Connection = "keep-alive";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        await http.Response.StartAsync(ct);

        await using var subscription = broadcaster.SubscribeAsync(ct).GetAsyncEnumerator(ct);
        var nextEvent = subscription.MoveNextAsync().AsTask();

        await http.Response.WriteAsync(": connected\n\n", ct);
        await http.Response.Body.FlushAsync(ct);

        while (await nextEvent)
        {
            var json = JsonSerializer.Serialize(subscription.Current);
            await http.Response.WriteAsync($"event: invalidation\ndata: {json}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
            nextEvent = subscription.MoveNextAsync().AsTask();
        }
    })
    .WithName("StreamInvalidations")
    .WithTags("Tags");

app.Run();

static string ToTierHeader(CacheTier tier) => tier switch
{
    CacheTier.L1 => "L1",
    CacheTier.L2 => "L2",
    CacheTier.Stale => "STALE",
    CacheTier.Origin => "ORIGIN",
    _ => "MISS"
};

static CacheEntryResponseDto ToEntryDto(CacheLookupResult lookup)
{
    var entry = lookup.Entry ?? throw new InvalidOperationException("Cannot map a cache miss to an entry response.");
    JsonElement value;
    try
    {
        value = JsonSerializer.Deserialize<JsonElement>(entry.Payload);
    }
    catch (JsonException)
    {
        value = JsonSerializer.SerializeToElement(Encoding.UTF8.GetString(entry.Payload));
    }

    return new CacheEntryResponseDto
    {
        Key = entry.Key,
        Value = value,
        ContentType = entry.ContentType,
        Tags = entry.Tags,
        CreatedAt = entry.CreatedAt,
        SoftExpiry = entry.SoftExpiry,
        HardExpiry = entry.HardExpiry,
        ComputeDurationMs = entry.ComputeDurationMs,
        Tier = ToTierHeader(lookup.Tier)
    };
}

static CacheStatsResponseDto ToStatsDto(CacheStats stats) => new()
{
    HitsL1 = stats.HitsL1,
    HitsL2 = stats.HitsL2,
    Misses = stats.Misses,
    CoalescedRequests = stats.CoalescedRequests,
    StaleServes = stats.StaleServes,
    Evictions = stats.Evictions,
    Invalidations = stats.Invalidations,
    OriginFetches = stats.OriginFetches,
    EarlyRefreshes = stats.EarlyRefreshes,
    HitRatio = stats.HitRatio,
    L1Entries = stats.L1Entries,
    L1Bytes = stats.L1Bytes
};

public partial class Program;
