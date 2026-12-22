using CacheForge.Application;
using CacheForge.Application.Abstractions;
using CacheForge.Infrastructure.Invalidation;
using CacheForge.Infrastructure.Metrics;
using CacheForge.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace CacheForge.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddCacheForgeInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CacheForgeOptions>(configuration.GetSection(CacheForgeOptions.SectionName));
        services.TryAddSingleton<ICacheMetrics, CacheMetrics>();

        var provider = configuration.GetSection(CacheForgeOptions.SectionName).GetSection("L2")["Provider"] ?? "Sqlite";
        if (string.Equals(provider, "Redis", StringComparison.OrdinalIgnoreCase))
        {
            services.TryAddSingleton<IConnectionMultiplexer>(sp =>
            {
                var options = sp.GetRequiredService<IOptions<CacheForgeOptions>>().Value.L2;
                return ConnectionMultiplexer.Connect(options.RedisConnection);
            });
            services.TryAddSingleton<IL2CacheStore>(sp =>
            {
                var options = sp.GetRequiredService<IOptions<CacheForgeOptions>>().Value.L2;
                var mux = sp.GetRequiredService<IConnectionMultiplexer>();
                var clock = sp.GetRequiredService<TimeProvider>();
                return new RedisL2CacheStore(mux, options.RedisKeyPrefix, clock);
            });
            services.TryAddSingleton<IInvalidationBroadcaster>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<InvalidationBroadcaster>>();
                var mux = sp.GetRequiredService<IConnectionMultiplexer>();
                return new InvalidationBroadcaster(logger, mux);
            });
        }
        else
        {
            services.TryAddSingleton<IL2CacheStore>(sp =>
            {
                var options = sp.GetRequiredService<IOptions<CacheForgeOptions>>().Value.L2;
                var clock = sp.GetRequiredService<TimeProvider>();
                var env = sp.GetService<IHostEnvironment>();
                var path = options.SqlitePath;
                if (!Path.IsPathRooted(path))
                {
                    var root = env?.ContentRootPath ?? AppContext.BaseDirectory;
                    path = Path.Combine(root, path);
                }

                return new SqliteL2CacheStore(path, clock);
            });
            services.TryAddSingleton<IInvalidationBroadcaster>(sp =>
            {
                var logger = sp.GetRequiredService<ILogger<InvalidationBroadcaster>>();
                return new InvalidationBroadcaster(logger);
            });
        }

        return services;
    }
}
