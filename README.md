# CacheForge

Production-grade **multi-tier cache and stampede-protection proxy** built with **.NET 10 / C# / ASP.NET Core**.

CacheForge sits in front of an origin and combines:

- **L1** bounded in-memory cache with O(1) **LRU** and **LFU** eviction
- **L2** pluggable backing store (**SQLite** by default, **Redis** optional)
- **Single-flight** request coalescing to stop thundering herds
- **Stale-while-revalidate (SWR)** so readers keep moving while a refresh runs
- **XFetch** probabilistic early expiration for hot keys
- **Tag-based cascading invalidation** across L1 + L2, broadcast over SSE (and Redis pub/sub)

## Architecture

```mermaid
flowchart LR
    Client[Client] --> API[CacheForge API]
    API --> SF[Single-flight coalescer]
    SF --> L1[L1 bounded memory<br/>LRU or LFU]
    L1 -->|miss| L2[L2 store<br/>SQLite or Redis]
    L2 -->|miss / XFetch / SWR refresh| Origin[Simulated origin]
    Origin --> L2
    L2 --> L1
    API --> SSE[SSE /api/stream/invalidations]
    Tags[POST /api/tags/tag/invalidate] --> L1
    Tags --> L2
    Tags --> SSE
```

### Read path

1. Look in L1. Fresh hits return immediately with `X-Cache-Tier: L1`.
2. On L1 miss, look in L2 and **promote** the entry into L1 (`X-Cache-Tier: L2`).
3. If the entry is past `softExpiry` but before `hardExpiry`, serve it as stale (`X-Cache-Tier: STALE`) and trigger **one** background refresh.
4. If the entry is gone or past `hardExpiry`, `GET` returns a miss. `POST /fetch` coalesces concurrent callers onto a single origin fetch.

### Single-flight

Concurrent misses for the same key share one in-flight `Task`. Waiters increment `coalesced_requests`. The origin is invoked once, then every waiter receives the same payload.

### Stale-while-revalidate

`PUT` / `fetch` accept `ttlSeconds` (fresh lifetime) and `staleTtlSeconds` (extra stale window):

- `softExpiry = now + ttlSeconds`
- `hardExpiry = softExpiry + staleTtlSeconds`

Readers that arrive in the stale window get the previous value immediately. Refreshable keys (those populated by `/fetch`) recompute in the background.

### XFetch math

CacheForge implements the XFetch probabilistic early expiration test:

```text
refresh if remainingTtl <= computeDuration * beta * -ln(rand)
```

- `computeDuration` is the last origin compute time in milliseconds
- `beta` defaults to `1.0` (higher refreshes earlier)
- `rand` is uniform in `(0, 1]`

Hot keys with expensive recomputation therefore refresh slightly *before* expiry, which breaks synchronized expiry spikes. Cold keys with tiny `-ln(rand)` windows almost never refresh early.

## Solution layout

```text
CacheForge.sln
src/CacheForge.Domain          CacheEntry, EvictionPolicy, CacheTier, CacheStats
src/CacheForge.Application     L1 cache, single-flight, SWR, XFetch, tag invalidation
src/CacheForge.Infrastructure  SQLite L2, Redis L2, metrics, invalidation broadcaster
src/CacheForge.Api             HTTP API, Swagger, ProblemDetails, SSE, /metrics
tests/CacheForge.UnitTests
tests/CacheForge.IntegrationTests
```

## Quickstart

Requirements: .NET 10 SDK.

```bash
dotnet restore CacheForge.sln
dotnet build CacheForge.sln -warnaserror
dotnet test CacheForge.sln
dotnet run --project src/CacheForge.Api
```

The API listens on `http://localhost:5090` by default. Swagger UI is at `/swagger`. SQLite creates `cacheforge.db` automatically.

### Docker Compose (API + Redis)

```bash
docker compose up --build
```

- API: `http://localhost:8080`
- Redis: `localhost:6379`

To run locally against Redis instead of SQLite:

```bash
CacheForge__L2__Provider=Redis CacheForge__L2__RedisConnection=localhost:6379 \
  dotnet run --project src/CacheForge.Api
```

## HTTP API

| Method | Path | Purpose |
| --- | --- | --- |
| `PUT` | `/api/cache/{key}` | Set value, TTL, stale TTL, tags |
| `GET` | `/api/cache/{key}` | Read value; `X-Cache-Tier: L1\|L2\|STALE\|MISS` |
| `DELETE` | `/api/cache/{key}` | Delete a key from L1 + L2 |
| `POST` | `/api/cache/{key}/fetch` | Fetch-through with single-flight, SWR, and XFetch |
| `POST` | `/api/tags/{tag}/invalidate` | Cascading tag invalidation |
| `GET` | `/api/stats` | JSON metrics snapshot |
| `GET` | `/api/stream/invalidations` | SSE invalidation stream |
| `GET` | `/health` | Liveness |
| `GET` | `/metrics` | Prometheus text format |

### curl walkthrough

```bash
# Liveness
curl -s http://localhost:5090/health

# Store a value for 60s fresh + 15s stale, tagged for later cascade
curl -s -X PUT http://localhost:5090/api/cache/product:99 \
  -H 'content-type: application/json' \
  -d '{"value":{"id":99,"name":"widget"},"ttlSeconds":60,"staleTtlSeconds":15,"tags":["tenant:42","product:99"]}'

# Read it (L1 hit)
curl -si http://localhost:5090/api/cache/product:99 | grep -E 'HTTP|X-Cache-Tier'

# Fetch-through demo: concurrent callers share one origin fetch
curl -s -X POST http://localhost:5090/api/cache/catalog/fetch \
  -H 'content-type: application/json' \
  -d '{"originLatencyMs":150,"ttlSeconds":10,"staleTtlSeconds":20,"tags":["tenant:42"]}'

# Watch invalidations
curl -N http://localhost:5090/api/stream/invalidations &

# Cascade-delete every key tagged tenant:42
curl -s -X POST http://localhost:5090/api/tags/tenant:42/invalidate

# JSON + Prometheus metrics
curl -s http://localhost:5090/api/stats
curl -s http://localhost:5090/metrics
```

## Configuration

```json
{
  "CacheForge": {
    "DefaultTtlSeconds": 60,
    "DefaultStaleTtlSeconds": 0,
    "L1": {
      "MaxEntries": 10000,
      "MaxBytes": 67108864,
      "EvictionPolicy": "LRU"
    },
    "L2": {
      "Provider": "Sqlite",
      "SqlitePath": "cacheforge.db",
      "RedisConnection": "localhost:6379",
      "RedisKeyPrefix": "cacheforge:"
    },
    "XFetch": { "Beta": 1.0 }
  }
}
```

Set `CacheForge:L1:EvictionPolicy` to `LFU` to switch the in-memory policy.

## Metrics

`GET /api/stats` and `GET /metrics` expose:

- `hits_l1`, `hits_l2`, `misses`, `hit_ratio`
- `coalesced_requests`, `stale_serves`
- `evictions`, `invalidations`
- `origin_fetches`, `early_refreshes`

## Tests

```bash
dotnet test CacheForge.sln
```

The suite covers LRU/LFU eviction, L1→L2 promotion, 50-way single-flight coalescing, SWR background refresh, XFetch early recompute, tag invalidation across L1+L2, TTL expiry, SQLite persistence, and the HTTP surface (including SSE).

## License

MIT
