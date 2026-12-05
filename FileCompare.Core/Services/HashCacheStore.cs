using Microsoft.Data.Sqlite;

namespace FileCompare.Core.Services;

public sealed record CachedFileFingerprint(
    long Size,
    long LastWriteTicks,
    ulong? QuickHash,
    string? FullHashHex);

/// <summary>
/// Incremental SQLite cache for file hashes to accelerate repeat scans.
/// </summary>
public sealed class HashCacheStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

    public HashCacheStore(string? databasePath = null)
    {
        var dbPath = databasePath ?? GetDefaultDatabasePath();
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connection = new SqliteConnection($"Data Source={dbPath};Cache=Shared");
        _connection.Open();

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            CREATE TABLE IF NOT EXISTS file_cache (
                path TEXT PRIMARY KEY,
                size INTEGER NOT NULL,
                last_write_ticks INTEGER NOT NULL,
                quick_hash INTEGER NULL,
                full_hash TEXT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public static string GetDefaultDatabasePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "FileCompare", "hash_cache.db");
    }

    public CachedFileFingerprint? TryGet(string path, long size, long lastWriteTicks)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                SELECT size, last_write_ticks, quick_hash, full_hash
                FROM file_cache
                WHERE path = $path
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$path", path);

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            long cachedSize = reader.GetInt64(0);
            long cachedTicks = reader.GetInt64(1);
            if (cachedSize != size || cachedTicks != lastWriteTicks)
            {
                return null;
            }

            ulong? quickHash = reader.IsDBNull(2) ? null : unchecked((ulong)reader.GetInt64(2));
            string? fullHash = reader.IsDBNull(3) ? null : reader.GetString(3);
            return new CachedFileFingerprint(cachedSize, cachedTicks, quickHash, fullHash);
        }
    }

    public void UpsertBatch(IEnumerable<(string Path, long Size, long LastWriteTicks, ulong? QuickHash, string? FullHashHex)> entries)
    {
        lock (_lock)
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO file_cache (path, size, last_write_ticks, quick_hash, full_hash)
                VALUES ($path, $size, $ticks, $quick, $full)
                ON CONFLICT(path) DO UPDATE SET
                    size = excluded.size,
                    last_write_ticks = excluded.last_write_ticks,
                    quick_hash = COALESCE(excluded.quick_hash, file_cache.quick_hash),
                    full_hash = COALESCE(excluded.full_hash, file_cache.full_hash);
                """;

            var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
            var pSize = cmd.Parameters.Add("$size", SqliteType.Integer);
            var pTicks = cmd.Parameters.Add("$ticks", SqliteType.Integer);
            var pQuick = cmd.Parameters.Add("$quick", SqliteType.Integer);
            var pFull = cmd.Parameters.Add("$full", SqliteType.Text);

            foreach (var entry in entries)
            {
                pPath.Value = entry.Path;
                pSize.Value = entry.Size;
                pTicks.Value = entry.LastWriteTicks;
                pQuick.Value = entry.QuickHash.HasValue ? unchecked((long)entry.QuickHash.Value) : DBNull.Value;
                pFull.Value = (object?)entry.FullHashHex ?? DBNull.Value;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose()
    {
        _connection.Dispose();
    }
}
