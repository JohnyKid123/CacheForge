namespace CacheForge.Application.Caching;

public static class CacheKeyValidator
{
    public const int MaxKeyLength = 512;
    public const int MaxTagLength = 128;
    public const int MaxTags = 32;

    public static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new CacheValidationException("Cache key is required.");
        }

        if (key.Length > MaxKeyLength)
        {
            throw new CacheValidationException($"Cache key must be at most {MaxKeyLength} characters.");
        }

        foreach (var ch in key)
        {
            if (char.IsControl(ch))
            {
                throw new CacheValidationException("Cache key must not contain control characters.");
            }
        }
    }

    public static IReadOnlyList<string> NormalizeTags(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return [];
        }

        var normalized = tags
            .Where(static t => !string.IsNullOrWhiteSpace(t))
            .Select(static t => t.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length > MaxTags)
        {
            throw new CacheValidationException($"At most {MaxTags} tags are allowed.");
        }

        foreach (var tag in normalized)
        {
            if (tag.Length > MaxTagLength)
            {
                throw new CacheValidationException($"Tag must be at most {MaxTagLength} characters.");
            }
        }

        return normalized;
    }

    public static void ValidateTtl(int ttlSeconds, int staleTtlSeconds)
    {
        if (ttlSeconds <= 0)
        {
            throw new CacheValidationException("ttlSeconds must be greater than zero.");
        }

        if (staleTtlSeconds < 0)
        {
            throw new CacheValidationException("staleTtlSeconds must be zero or greater.");
        }
    }
}

public sealed class CacheValidationException : Exception
{
    public CacheValidationException(string message)
        : base(message)
    {
    }
}
