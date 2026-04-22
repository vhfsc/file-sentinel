using System.Numerics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;

namespace FileSentinel.Infrastructure.VectorStore;

public class SqliteVectorStore : IVectorStore, IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ILogger<SqliteVectorStore> _logger;
    private bool _initialized;

    public SqliteVectorStore(IOptions<StorageOptions> options, ILogger<SqliteVectorStore> logger)
    {
        _logger = logger;
        var dbPath = AppPathResolver.ResolveFromAppBase(
            string.IsNullOrWhiteSpace(options.Value.VectorDatabasePath)
                ? "./data/vectors.db"
                : options.Value.VectorDatabasePath);
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        _connection = new SqliteConnection($"Data Source={dbPath}");
    }

    private async Task EnsureInitializedAsync()
    {
        if (_initialized) return;

        await _connection.OpenAsync();
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS vectors (
                id TEXT PRIMARY KEY,
                content TEXT NOT NULL,
                embedding BLOB NOT NULL,
                metadata TEXT NOT NULL DEFAULT '{}'
            );
            """;
        await cmd.ExecuteNonQueryAsync();
        _initialized = true;
        _logger.LogInformation("Vector store initialized");
    }

    public async Task UpsertAsync(string id, string content, float[] embedding,
        Dictionary<string, string>? metadata = null, CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO vectors (id, content, embedding, metadata)
            VALUES (@id, @content, @embedding, @metadata)
            ON CONFLICT(id) DO UPDATE SET
                content = excluded.content,
                embedding = excluded.embedding,
                metadata = excluded.metadata;
            """;

        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@content", content);
        cmd.Parameters.AddWithValue("@embedding", SerializeEmbedding(embedding));
        cmd.Parameters.AddWithValue("@metadata",
            JsonSerializer.Serialize(metadata ?? new Dictionary<string, string>()));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<VectorSearchResult>> SimilaritySearchAsync(
        float[] queryEmbedding, int limit = 10, double minScore = 0.3,
        CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        // Brute-force cosine similarity — fine for <100k docs
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, content, embedding, metadata FROM vectors";

        var results = new List<(string Id, double Score, string Content, Dictionary<string, string> Metadata)>();

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetString(0);
            var content = reader.GetString(1);
            var blob = (byte[])reader[2];
            var metaJson = reader.GetString(3);
            var storedEmbedding = DeserializeEmbedding(blob);

            var score = CosineSimilarity(queryEmbedding, storedEmbedding);
            if (score >= minScore)
            {
                var meta = JsonSerializer.Deserialize<Dictionary<string, string>>(metaJson)
                           ?? new Dictionary<string, string>();
                results.Add((id, score, content, meta));
            }
        }

        return results
            .OrderByDescending(r => r.Score)
            .Take(limit)
            .Select(r => new VectorSearchResult(r.Id, r.Score, r.Content, r.Metadata))
            .ToList();
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM vectors WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteByFileIdAsync(string fileId, CancellationToken ct = default)
    {
        await EnsureInitializedAsync();

        // Delete all chunks for this file: IDs are either the fileId itself or fileId_chunk_N
        await using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM vectors WHERE id = @id OR id LIKE @prefix";
        cmd.Parameters.AddWithValue("@id", fileId);
        cmd.Parameters.AddWithValue("@prefix", fileId + "_chunk_%");
        var deleted = await cmd.ExecuteNonQueryAsync(ct);
        if (deleted > 0)
            _logger.LogDebug("Deleted {Count} vector entries for file {FileId}", deleted, fileId);
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;

        var dotProduct = 0d;
        var normA = 0d;
        var normB = 0d;

        for (int i = 0; i < a.Length; i++)
        {
            dotProduct += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom == 0 ? 0 : dotProduct / denom;
    }

    private static byte[] SerializeEmbedding(float[] embedding)
    {
        var bytes = new byte[embedding.Length * sizeof(float)];
        Buffer.BlockCopy(embedding, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] DeserializeEmbedding(byte[] bytes)
    {
        var floats = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
        return floats;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection.State != System.Data.ConnectionState.Closed)
            await _connection.CloseAsync();
        await _connection.DisposeAsync();
    }
}
