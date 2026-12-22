using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace CacheForge.IntegrationTests;

public class CacheForgeApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"cacheforge-it-{Guid.NewGuid():N}.db");

    protected virtual int MaxEntries => 1000;

    protected virtual string EvictionPolicy => "LRU";

    public string DatabasePath => _dbPath;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CacheForge:L1:MaxEntries"] = MaxEntries.ToString(),
                ["CacheForge:L1:MaxBytes"] = "1048576",
                ["CacheForge:L1:EvictionPolicy"] = EvictionPolicy,
                ["CacheForge:L2:Provider"] = "Sqlite",
                ["CacheForge:L2:SqlitePath"] = _dbPath,
                ["CacheForge:XFetch:Beta"] = "1.0",
                ["CacheForge:DefaultTtlSeconds"] = "60",
                ["CacheForge:DefaultStaleTtlSeconds"] = "0"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var candidate in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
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

public sealed class BoundedL1ApiFactory : CacheForgeApiFactory
{
    protected override int MaxEntries => 1;
}

public sealed class LfuApiFactory : CacheForgeApiFactory
{
    protected override int MaxEntries => 8;

    protected override string EvictionPolicy => "LFU";
}
