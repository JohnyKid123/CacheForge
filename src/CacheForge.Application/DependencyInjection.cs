using CacheForge.Application.Abstractions;
using CacheForge.Application.Caching;
using CacheForge.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CacheForge.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddCacheForgeApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CacheForgeOptions>(configuration.GetSection(CacheForgeOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICacheRandom, SystemCacheRandom>();
        services.TryAddSingleton<XFetchCalculator>();
        services.TryAddSingleton<IOriginFetcher, SimulatedOriginFetcher>();
        services.TryAddSingleton<IL1Cache>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<CacheForgeOptions>>().Value.L1;
            var metrics = sp.GetRequiredService<ICacheMetrics>();
            return new BoundedMemoryCache(
                options.MaxEntries,
                options.MaxBytes,
                options.EvictionPolicy,
                _ => metrics.RecordEviction());
        });
        services.TryAddSingleton<ICacheService, MultiTierCacheService>();
        return services;
    }
}
