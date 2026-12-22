namespace CacheForge.Application.Abstractions;

public interface ICacheRandom
{
    /// <summary>Uniform sample in (0, 1].</summary>
    double NextUnitInterval();
}
