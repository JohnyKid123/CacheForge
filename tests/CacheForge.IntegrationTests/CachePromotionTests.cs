using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CacheForge.IntegrationTests;

public sealed class CachePromotionTests
{
    [Fact]
    public async Task L1Eviction_GetPromotesFromL2()
    {
        await using var factory = new BoundedL1ApiFactory();
        var client = factory.CreateClient();
        var a = "promo-a-" + Guid.NewGuid().ToString("N");
        var b = "promo-b-" + Guid.NewGuid().ToString("N");

        await Put(client, a);
        await Put(client, b);

        var getA = await client.GetAsync($"/api/cache/{a}");
        Assert.Equal(HttpStatusCode.OK, getA.StatusCode);
        Assert.Equal("L2", getA.Headers.GetValues("X-Cache-Tier").Single());

        var getAAgain = await client.GetAsync($"/api/cache/{a}");
        Assert.Equal("L1", getAAgain.Headers.GetValues("X-Cache-Tier").Single());
    }

    [Fact]
    public async Task Sqlite_SurvivesNewHost_ForSameDatabase()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"cacheforge-persist-{Guid.NewGuid():N}.db");
        var key = "persist-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var factory = new PersistentFactory(dbPath))
            {
                var client = factory.CreateClient();
                await Put(client, key);
            }

            await using (var factory = new PersistentFactory(dbPath))
            {
                var client = factory.CreateClient();
                var get = await client.GetAsync($"/api/cache/{key}");
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                Assert.Equal("L2", get.Headers.GetValues("X-Cache-Tier").Single());
                var body = await get.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal(key, body.GetProperty("value").GetProperty("key").GetString());
            }
        }
        finally
        {
            foreach (var candidate in new[] { dbPath, dbPath + "-wal", dbPath + "-shm" })
            {
                try
                {
                    if (File.Exists(candidate))
                    {
                        File.Delete(candidate);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }

    [Fact]
    public async Task LfuPolicy_HostStartsAndServes()
    {
        await using var factory = new LfuApiFactory();
        var client = factory.CreateClient();
        var key = "lfu-" + Guid.NewGuid().ToString("N");
        await Put(client, key);
        var get = await client.GetAsync($"/api/cache/{key}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal("L1", get.Headers.GetValues("X-Cache-Tier").Single());
    }

    private static async Task Put(HttpClient client, string key)
    {
        var response = await client.PutAsJsonAsync($"/api/cache/{key}", new
        {
            value = new { key },
            ttlSeconds = 60
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed class PersistentFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath;

        public PersistentFactory(string dbPath)
        {
            _dbPath = dbPath;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["CacheForge:L2:Provider"] = "Sqlite",
                    ["CacheForge:L2:SqlitePath"] = _dbPath,
                    ["CacheForge:L1:MaxEntries"] = "1000"
                });
            });
        }
    }
}
