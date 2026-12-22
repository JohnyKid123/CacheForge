using System.Globalization;
using System.Text;
using CacheForge.Domain;

namespace CacheForge.Infrastructure.Metrics;

public static class PrometheusFormatter
{
    public static string Format(CacheStats stats)
    {
        var sb = new StringBuilder();
        AppendCounter(sb, "cacheforge_hits_l1", "L1 cache hits", stats.HitsL1);
        AppendCounter(sb, "cacheforge_hits_l2", "L2 cache hits", stats.HitsL2);
        AppendCounter(sb, "cacheforge_misses", "Cache misses", stats.Misses);
        AppendCounter(sb, "cacheforge_coalesced_requests", "Single-flight coalesced requests", stats.CoalescedRequests);
        AppendCounter(sb, "cacheforge_stale_serves", "Stale-while-revalidate serves", stats.StaleServes);
        AppendCounter(sb, "cacheforge_evictions", "L1 evictions", stats.Evictions);
        AppendCounter(sb, "cacheforge_invalidations", "Key and tag invalidations", stats.Invalidations);
        AppendCounter(sb, "cacheforge_origin_fetches", "Origin fetches", stats.OriginFetches);
        AppendCounter(sb, "cacheforge_early_refreshes", "XFetch early refreshes", stats.EarlyRefreshes);
        AppendGauge(sb, "cacheforge_hit_ratio", "Cache hit ratio", stats.HitRatio);
        AppendGauge(sb, "cacheforge_l1_entries", "Current L1 entry count", stats.L1Entries);
        AppendGauge(sb, "cacheforge_l1_bytes", "Current L1 byte usage", stats.L1Bytes);
        return sb.ToString();
    }

    private static void AppendCounter(StringBuilder sb, string name, string help, long value)
    {
        sb.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        sb.Append("# TYPE ").Append(name).Append(" counter\n");
        sb.Append(name).Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private static void AppendGauge(StringBuilder sb, string name, string help, double value)
    {
        sb.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        sb.Append("# TYPE ").Append(name).Append(" gauge\n");
        sb.Append(name).Append(' ').Append(value.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
    }
}
