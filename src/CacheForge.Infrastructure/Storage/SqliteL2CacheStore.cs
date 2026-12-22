using System.Text.Json;
using CacheForge.Application.Abstractions;
using CacheForge.Domain;
using Microsoft.Data.Sqlite;

namespace CacheForge.Infrastructure.Storage;

public sealed class SqliteL2CacheStore : IL2CacheStore, IAsyncDisposable, IDisposable
{
    private readonly string _connectionString;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    public SqliteL2CacheStore(string databasePath, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _clock = clock;
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public async Task<CacheEntry?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT key, payload, content_type, tags, created_at, soft_expiry, hard_expiry, compute_duration_ms, access_count, last_accessed_at
                FROM cache_entries
                WHERE key = $key
                """;
            command.Parameters.AddWithValue("$key", key);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var entry = ReadEntry(reader);
            if (entry.IsExpired(_clock.GetUtcNow()))
            {
                await reader.DisposeAsync().ConfigureAwait(false);
                await DeleteUnlockedAsync(connection, key, cancellationToken).ConfigureAwait(false);
                return null;
            }

            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SetAsync(CacheEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (var deleteTags = connection.CreateCommand())
            {
                deleteTags.Transaction = transaction;
                deleteTags.CommandText = "DELETE FROM cache_tags WHERE key = $key";
                deleteTags.Parameters.AddWithValue("$key", entry.Key);
                await deleteTags.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var upsert = connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText =
                    """
                    INSERT INTO cache_entries (key, payload, content_type, tags, created_at, soft_expiry, hard_expiry, compute_duration_ms, access_count, last_accessed_at, size_bytes)
                    VALUES ($key, $payload, $contentType, $tags, $createdAt, $softExpiry, $hardExpiry, $computeDurationMs, $accessCount, $lastAccessedAt, $sizeBytes)
                    ON CONFLICT(key) DO UPDATE SET
                        payload = excluded.payload,
                        content_type = excluded.content_type,
                        tags = excluded.tags,
                        created_at = excluded.created_at,
                        soft_expiry = excluded.soft_expiry,
                        hard_expiry = excluded.hard_expiry,
                        compute_duration_ms = excluded.compute_duration_ms,
                        access_count = excluded.access_count,
                        last_accessed_at = excluded.last_accessed_at,
                        size_bytes = excluded.size_bytes
                    """;
                upsert.Parameters.AddWithValue("$key", entry.Key);
                upsert.Parameters.AddWithValue("$payload", entry.Payload);
                upsert.Parameters.AddWithValue("$contentType", entry.ContentType);
                upsert.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(entry.Tags));
                upsert.Parameters.AddWithValue("$createdAt", entry.CreatedAt.ToString("O"));
                upsert.Parameters.AddWithValue("$softExpiry", entry.SoftExpiry.ToString("O"));
                upsert.Parameters.AddWithValue("$hardExpiry", entry.HardExpiry.ToString("O"));
                upsert.Parameters.AddWithValue("$computeDurationMs", entry.ComputeDurationMs);
                upsert.Parameters.AddWithValue("$accessCount", entry.AccessCount);
                upsert.Parameters.AddWithValue("$lastAccessedAt", entry.LastAccessedAt.ToString("O"));
                upsert.Parameters.AddWithValue("$sizeBytes", entry.EstimatedSizeBytes);
                await upsert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var tag in entry.Tags)
            {
                await using var insertTag = connection.CreateCommand();
                insertTag.Transaction = transaction;
                insertTag.CommandText = "INSERT OR IGNORE INTO cache_tags (tag, key) VALUES ($tag, $key)";
                insertTag.Parameters.AddWithValue("$tag", tag);
                insertTag.Parameters.AddWithValue("$key", entry.Key);
                await insertTag.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            return await DeleteUnlockedAsync(connection, key, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetKeysByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            return await GetKeysByTagUnlockedAsync(connection, tag, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var keys = await GetKeysByTagUnlockedAsync(connection, tag, cancellationToken, transaction).ConfigureAwait(false);

            foreach (var key in keys)
            {
                await using var deleteTags = connection.CreateCommand();
                deleteTags.Transaction = transaction;
                deleteTags.CommandText = "DELETE FROM cache_tags WHERE key = $key";
                deleteTags.Parameters.AddWithValue("$key", key);
                await deleteTags.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using var deleteEntry = connection.CreateCommand();
                deleteEntry.Transaction = transaction;
                deleteEntry.CommandText = "DELETE FROM cache_entries WHERE key = $key";
                deleteEntry.Parameters.AddWithValue("$key", key);
                await deleteEntry.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return keys;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM cache_entries";
            var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Convert.ToInt32(result);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS cache_entries (
                    key TEXT PRIMARY KEY,
                    payload BLOB NOT NULL,
                    content_type TEXT NOT NULL,
                    tags TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    soft_expiry TEXT NOT NULL,
                    hard_expiry TEXT NOT NULL,
                    compute_duration_ms INTEGER NOT NULL,
                    access_count INTEGER NOT NULL,
                    last_accessed_at TEXT NOT NULL,
                    size_bytes INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS cache_tags (
                    tag TEXT NOT NULL,
                    key TEXT NOT NULL,
                    PRIMARY KEY (tag, key)
                );
                CREATE INDEX IF NOT EXISTS idx_cache_tags_tag ON cache_tags(tag);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static CacheEntry ReadEntry(SqliteDataReader reader)
    {
        var tagsJson = reader.GetString(3);
        var tags = JsonSerializer.Deserialize<string[]>(tagsJson) ?? [];
        return new CacheEntry
        {
            Key = reader.GetString(0),
            Payload = (byte[])reader[1],
            ContentType = reader.GetString(2),
            Tags = tags,
            CreatedAt = DateTimeOffset.Parse(reader.GetString(4)),
            SoftExpiry = DateTimeOffset.Parse(reader.GetString(5)),
            HardExpiry = DateTimeOffset.Parse(reader.GetString(6)),
            ComputeDurationMs = reader.GetInt64(7),
            AccessCount = reader.GetInt64(8),
            LastAccessedAt = DateTimeOffset.Parse(reader.GetString(9))
        };
    }

    private static async Task<bool> DeleteUnlockedAsync(SqliteConnection connection, string key, CancellationToken cancellationToken)
    {
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var deleteTags = connection.CreateCommand())
        {
            deleteTags.Transaction = transaction;
            deleteTags.CommandText = "DELETE FROM cache_tags WHERE key = $key";
            deleteTags.Parameters.AddWithValue("$key", key);
            await deleteTags.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int affected;
        await using (var deleteEntry = connection.CreateCommand())
        {
            deleteEntry.Transaction = transaction;
            deleteEntry.CommandText = "DELETE FROM cache_entries WHERE key = $key";
            deleteEntry.Parameters.AddWithValue("$key", key);
            affected = await deleteEntry.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return affected > 0;
    }

    private static async Task<IReadOnlyList<string>> GetKeysByTagUnlockedAsync(
        SqliteConnection connection,
        string tag,
        CancellationToken cancellationToken,
        SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT key FROM cache_tags WHERE tag = $tag";
        command.Parameters.AddWithValue("$tag", tag);

        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }
}
