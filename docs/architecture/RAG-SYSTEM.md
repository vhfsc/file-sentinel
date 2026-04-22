# File Sentinel — RAG System Design

**Date:** 2026-04-12  
**References:** ADR-016 (Memory Architecture), ADR-017 (AI Integration)

---

## 1. Overview

The RAG (Retrieval-Augmented Generation) system enables users to ask natural language questions about their processed files. It combines:
- **SQL keyword search** — fast filtering by tags, dates, document types
- **Vector similarity search** — semantic matching against embeddings
- **Reciprocal Rank Fusion (RRF)** — merges results from both sources
- **LLM generation** — synthesizes a natural language answer from retrieved context

---

## 2. Architecture

```
User Query: "How much did I pay in water bills this month?"
    │
    ▼
┌────────────────────────┐
│    Query Parser         │  Parse shortcodes, time filters, tag filters
│    (deterministic)      │  Output: {semantic: "water bills payment",
│                         │           tags: ["invoices"], timeRange: thisMonth}
└──────────┬─────────────┘
           │
    ┌──────┴──────┐
    │             │
    ▼             ▼
┌──────────┐ ┌──────────────┐
│ SQL      │ │ Vector       │
│ Search   │ │ Search       │
│          │ │              │
│ WHERE    │ │ Cosine sim   │
│ tag,date │ │ on embedding │
│ keyword  │ │ of "water    │
│          │ │ bills"       │
└────┬─────┘ └──────┬───────┘
     │               │
     ▼               ▼
┌────────────────────────┐
│  Reciprocal Rank       │  Merge & deduplicate
│  Fusion (RRF)          │  Weight: SQL=0.4, Vector=0.6
└──────────┬─────────────┘
           │
           ▼
┌────────────────────────┐
│  Context Builder       │  Format retrieved docs for LLM
│  (token budget)        │  Truncate to MaxContextTokens
└──────────┬─────────────┘
           │
           ▼
┌────────────────────────┐
│  RAG Generation        │  LLM generates answer from context
│  (LLM call)            │  Temperature: 0.1 (factual)
└──────────┬─────────────┘
           │
           ▼
┌────────────────────────┐
│  Response with         │  Answer text + source citations
│  citations             │  + relevant file references
└────────────────────────┘
```

---

## 3. Query Parser

```csharp
namespace FileSentinel.Application.Features.Rag.Services;

public class RagQueryParser
{
    private static readonly Dictionary<string, Func<DateTime>> TimeShortcodes = new(
        StringComparer.OrdinalIgnoreCase)
    {
        ["@today"] = () => DateTime.UtcNow.Date,
        ["@yesterday"] = () => DateTime.UtcNow.Date.AddDays(-1),
        ["@thisweek"] = () => DateTime.UtcNow.Date.AddDays(-(int)DateTime.UtcNow.DayOfWeek),
        ["@lastweek"] = () => DateTime.UtcNow.Date.AddDays(-(int)DateTime.UtcNow.DayOfWeek - 7),
        ["@thismonth"] = () => new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1),
        ["@lastmonth"] = () => new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1).AddMonths(-1),
        ["@thisyear"] = () => new DateTime(DateTime.UtcNow.Year, 1, 1),
        ["@lastyear"] = () => new DateTime(DateTime.UtcNow.Year - 1, 1, 1),
    };

    public ParsedQuery Parse(string userMessage)
    {
        var result = new ParsedQuery { OriginalQuery = userMessage };
        var remaining = userMessage;

        // Extract tag shortcodes (#invoices, #receipts, etc.)
        var tagPattern = new Regex(@"#(\w+)", RegexOptions.IgnoreCase);
        foreach (Match match in tagPattern.Matches(remaining))
        {
            result.TagFilters.Add(match.Groups[1].Value.ToLowerInvariant());
        }
        remaining = tagPattern.Replace(remaining, "").Trim();

        // Extract time shortcodes (@thismonth, @today, etc.)
        foreach (var (shortcode, dateFunc) in TimeShortcodes)
        {
            if (remaining.Contains(shortcode, StringComparison.OrdinalIgnoreCase))
            {
                result.TimeRangeStart = dateFunc();
                
                // Determine end of time range based on shortcode
                result.TimeRangeEnd = shortcode.ToLowerInvariant() switch
                {
                    "@today" or "@yesterday" => result.TimeRangeStart.Value.AddDays(1),
                    "@thisweek" or "@lastweek" => result.TimeRangeStart.Value.AddDays(7),
                    "@thismonth" or "@lastmonth" => result.TimeRangeStart.Value.AddMonths(1),
                    "@thisyear" or "@lastyear" => result.TimeRangeStart.Value.AddYears(1),
                    _ => null
                };

                remaining = remaining.Replace(shortcode, "", StringComparison.OrdinalIgnoreCase).Trim();
            }
        }

        // What's left is the semantic query
        result.SemanticQuery = remaining.Trim();
        if (string.IsNullOrWhiteSpace(result.SemanticQuery))
            result.SemanticQuery = userMessage; // Use full query if all was shortcodes

        return result;
    }
}

public class ParsedQuery
{
    public string OriginalQuery { get; set; } = "";
    public string SemanticQuery { get; set; } = "";
    public List<string> TagFilters { get; set; } = [];
    public DateTime? TimeRangeStart { get; set; }
    public DateTime? TimeRangeEnd { get; set; }
}
```

---

## 4. Hybrid Retrieval Service

```csharp
namespace FileSentinel.Application.Features.Rag.Services;

public class HybridRetrievalService : IRetrievalService
{
    private readonly ApplicationDbContext _db;
    private readonly IVectorStore _vectorStore;
    private readonly IEmbeddingService _embedding;
    private readonly RagQueryParser _queryParser;
    private readonly IOptions<RagOptions> _options;
    private readonly ILogger<HybridRetrievalService> _logger;

    public HybridRetrievalService(
        ApplicationDbContext db,
        IVectorStore vectorStore,
        IEmbeddingService embedding,
        RagQueryParser queryParser,
        IOptions<RagOptions> options,
        ILogger<HybridRetrievalService> logger)
    {
        _db = db;
        _vectorStore = vectorStore;
        _embedding = embedding;
        _queryParser = queryParser;
        _options = options;
        _logger = logger;
    }

    public async Task<IReadOnlyList<RetrievedDocument>> RetrieveAsync(
        string userMessage, CancellationToken ct)
    {
        var parsed = _queryParser.Parse(userMessage);
        
        _logger.LogInformation(
            "RAG Query: semantic='{Semantic}', tags=[{Tags}], timeRange={Start}-{End}",
            parsed.SemanticQuery, 
            string.Join(",", parsed.TagFilters),
            parsed.TimeRangeStart, parsed.TimeRangeEnd);

        // Run SQL and Vector searches in parallel
        var sqlTask = SearchSqlAsync(parsed, ct);
        var vectorTask = SearchVectorAsync(parsed, ct);
        
        await Task.WhenAll(sqlTask, vectorTask);
        
        var sqlResults = await sqlTask;
        var vectorResults = await vectorTask;

        // Reciprocal Rank Fusion
        var merged = RecipRankFusion(sqlResults, vectorResults);

        return merged
            .Take(_options.Value.MaxRetrievedDocuments)
            .ToList();
    }

    private async Task<List<ScoredDocument>> SearchSqlAsync(
        ParsedQuery query, CancellationToken ct)
    {
        var dbQuery = _db.ProcessedFiles
            .Include(f => f.Tags)
            .Where(f => f.Status == ProcessingStatus.Completed)
            .AsQueryable();

        // Apply tag filters
        if (query.TagFilters.Count > 0)
        {
            dbQuery = dbQuery.Where(f => 
                f.Tags.Any(t => query.TagFilters.Contains(t.Name)) ||
                query.TagFilters.Contains(f.PrimaryTag));
        }

        // Apply time range
        if (query.TimeRangeStart.HasValue)
        {
            dbQuery = dbQuery.Where(f => f.ProcessedAt >= query.TimeRangeStart.Value);
        }
        if (query.TimeRangeEnd.HasValue)
        {
            dbQuery = dbQuery.Where(f => f.ProcessedAt < query.TimeRangeEnd.Value);
        }

        // Keyword search in summary and full extraction
        if (!string.IsNullOrWhiteSpace(query.SemanticQuery))
        {
            var keywords = query.SemanticQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var keyword in keywords)
            {
                var kw = keyword; // Closure capture
                dbQuery = dbQuery.Where(f => 
                    f.Summary.Contains(kw) || 
                    f.FullExtraction.Contains(kw) ||
                    f.StructuredDataJson.Contains(kw));
            }
        }

        var results = await dbQuery
            .OrderByDescending(f => f.ProcessedAt)
            .Take(20)
            .ToListAsync(ct);

        return results.Select((f, i) => new ScoredDocument
        {
            Id = f.Id,
            Score = 1.0 / (i + 1), // Rank-based score
            File = f,
            Source = "sql"
        }).ToList();
    }

    private async Task<List<ScoredDocument>> SearchVectorAsync(
        ParsedQuery query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query.SemanticQuery))
            return [];

        var queryEmbedding = await _embedding.GenerateEmbeddingAsync(
            query.SemanticQuery, ct);

        var vectorResults = await _vectorStore.SimilaritySearchAsync(
            queryEmbedding,
            limit: 20,
            minScore: _options.Value.MinSimilarityScore,
            ct: ct);

        var fileIds = vectorResults.Select(r => Guid.Parse(r.Id)).ToList();
        var files = await _db.ProcessedFiles
            .Include(f => f.Tags)
            .Where(f => fileIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, ct);

        return vectorResults
            .Where(r => files.ContainsKey(Guid.Parse(r.Id)))
            .Select(r => new ScoredDocument
            {
                Id = Guid.Parse(r.Id),
                Score = r.Score,
                File = files[Guid.Parse(r.Id)],
                Source = "vector"
            }).ToList();
    }

    /// <summary>
    /// Reciprocal Rank Fusion: merges results from multiple retrieval sources.
    /// RRF score = sum(1 / (k + rank_i)) for each source.
    /// </summary>
    private List<RetrievedDocument> RecipRankFusion(
        List<ScoredDocument> sqlResults, 
        List<ScoredDocument> vectorResults)
    {
        const int k = 60; // Standard RRF constant
        var sqlWeight = _options.Value.SqlWeight;
        var vectorWeight = _options.Value.VectorWeight;

        var scores = new Dictionary<Guid, (double Score, ProcessedFile File)>();

        for (int i = 0; i < sqlResults.Count; i++)
        {
            var doc = sqlResults[i];
            var rrfScore = sqlWeight * (1.0 / (k + i + 1));
            if (scores.ContainsKey(doc.Id))
                scores[doc.Id] = (scores[doc.Id].Score + rrfScore, doc.File);
            else
                scores[doc.Id] = (rrfScore, doc.File);
        }

        for (int i = 0; i < vectorResults.Count; i++)
        {
            var doc = vectorResults[i];
            var rrfScore = vectorWeight * (1.0 / (k + i + 1));
            if (scores.ContainsKey(doc.Id))
                scores[doc.Id] = (scores[doc.Id].Score + rrfScore, doc.File);
            else
                scores[doc.Id] = (rrfScore, doc.File);
        }

        return scores
            .OrderByDescending(s => s.Value.Score)
            .Select(s => new RetrievedDocument
            {
                FileId = s.Key,
                FileName = s.Value.File.OriginalFileName,
                Summary = s.Value.File.Summary,
                StructuredData = s.Value.File.StructuredDataJson,
                DocumentType = s.Value.File.DocumentType,
                PrimaryTag = s.Value.File.PrimaryTag,
                ProcessedAt = s.Value.File.ProcessedAt,
                RelevanceScore = s.Value.Score
            })
            .ToList();
    }
}

// Models
public class ScoredDocument
{
    public Guid Id { get; set; }
    public double Score { get; set; }
    public ProcessedFile File { get; set; } = null!;
    public string Source { get; set; } = "";
}

public class RetrievedDocument
{
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string Summary { get; set; } = "";
    public string StructuredData { get; set; } = "";
    public DocumentType DocumentType { get; set; }
    public string PrimaryTag { get; set; } = "";
    public DateTime? ProcessedAt { get; set; }
    public double RelevanceScore { get; set; }
}
```

---

## 5. RAG Query Handler

```csharp
namespace FileSentinel.Application.Features.Rag.Queries;

public record RagQueryCommand(string UserMessage, Guid? ConversationId = null);

public class RagQueryHandler
{
    private readonly IRetrievalService _retrieval;
    private readonly ILlmService _llm;
    private readonly IOptions<RagOptions> _ragOptions;
    private readonly ILogger<RagQueryHandler> _logger;

    public RagQueryHandler(
        IRetrievalService retrieval,
        ILlmService llm,
        IOptions<RagOptions> ragOptions,
        ILogger<RagQueryHandler> logger)
    {
        _retrieval = retrieval;
        _llm = llm;
        _ragOptions = ragOptions;
        _logger = logger;
    }

    public async Task<Result<RagResponse>> Handle(RagQueryCommand command, CancellationToken ct)
    {
        // 1. Retrieve relevant documents
        var documents = await _retrieval.RetrieveAsync(command.UserMessage, ct);

        if (documents.Count == 0)
        {
            return Result.Ok(new RagResponse
            {
                Answer = "I couldn't find any documents matching your query. " +
                    "Try using tag shortcodes like #invoices or #receipts, " +
                    "or adjust your search terms.",
                Sources = [],
                DocumentsSearched = 0
            });
        }

        // 2. Build context from retrieved documents
        var context = BuildContext(documents);

        // 3. Generate answer with LLM
        var systemPrompt = """
            You are a helpful assistant that answers questions based on the user's processed files.
            Use ONLY the provided document context to answer. If the information isn't in the context,
            say so clearly. Always cite which file(s) your answer comes from.
            
            When answering about amounts or numbers, be precise and show calculations if aggregating.
            Format currency values consistently. Use bullet points for lists.
            
            Current date: {DATE}
            """.Replace("{DATE}", DateTime.UtcNow.ToString("yyyy-MM-dd"));

        var userPrompt = $"""
            ## Retrieved Documents
            
            {context}
            
            ## Question
            
            {command.UserMessage}
            """;

        var answer = await _llm.GenerateAsync(systemPrompt, userPrompt, temperature: 0.1f, ct: ct);

        return Result.Ok(new RagResponse
        {
            Answer = answer,
            Sources = documents.Select(d => new SourceReference
            {
                FileId = d.FileId,
                FileName = d.FileName,
                DocumentType = d.DocumentType.ToString(),
                Tag = d.PrimaryTag,
                Relevance = d.RelevanceScore
            }).ToList(),
            DocumentsSearched = documents.Count
        });
    }

    private string BuildContext(IReadOnlyList<RetrievedDocument> documents)
    {
        var sb = new StringBuilder();
        var tokenBudget = _ragOptions.Value.MaxContextTokens;
        var estimatedChars = tokenBudget * 4; // ~4 chars per token

        foreach (var doc in documents)
        {
            var docBlock = $"""
                ### {doc.FileName} [{doc.DocumentType}] (Tag: {doc.PrimaryTag})
                **Processed:** {doc.ProcessedAt:yyyy-MM-dd}
                **Summary:** {doc.Summary}
                **Extracted Data:**
                ```json
                {doc.StructuredData}
                ```
                
                ---
                
                """;

            if (sb.Length + docBlock.Length > estimatedChars)
                break;

            sb.Append(docBlock);
        }

        return sb.ToString();
    }
}

public class RagResponse
{
    public string Answer { get; set; } = "";
    public List<SourceReference> Sources { get; set; } = [];
    public int DocumentsSearched { get; set; }
}

public class SourceReference
{
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string DocumentType { get; set; } = "";
    public string Tag { get; set; } = "";
    public double Relevance { get; set; }
}
```

---

## 6. Vector Store (sqlite-vec)

```csharp
namespace FileSentinel.Infrastructure.VectorStorage;

/// <summary>
/// Vector store using sqlite-vec extension for fast approximate nearest neighbor search.
/// Falls back to brute-force cosine similarity if the extension isn't available.
/// </summary>
public class SqliteVecStore : IVectorStore
{
    private readonly string _dbPath;
    private readonly ILogger<SqliteVecStore> _logger;
    private bool _vecExtensionAvailable;

    public SqliteVecStore(IOptions<StorageOptions> options, ILogger<SqliteVecStore> logger)
    {
        _dbPath = options.Value.VectorDatabasePath;
        _logger = logger;
        InitializeDatabase();
    }

    private void InitializeDatabase()
    {
        using var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();

        // Try to load sqlite-vec extension
        try
        {
            connection.LoadExtension("vec0");
            _vecExtensionAvailable = true;
            _logger.LogInformation("sqlite-vec extension loaded successfully");

            // Create virtual table for vector search
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE VIRTUAL TABLE IF NOT EXISTS vec_documents USING vec0(
                    id TEXT PRIMARY KEY,
                    embedding float[768]
                );
                """;
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("sqlite-vec not available, using brute-force similarity. {Error}", ex.Message);
            _vecExtensionAvailable = false;
        }

        // Create metadata table (always works)
        using var metaCmd = connection.CreateCommand();
        metaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS document_vectors (
                id TEXT PRIMARY KEY,
                content TEXT NOT NULL,
                embedding BLOB NOT NULL,
                metadata_json TEXT,
                created_at TEXT DEFAULT (datetime('now'))
            );
            """;
        metaCmd.ExecuteNonQuery();
    }

    public async Task UpsertAsync(VectorDocument document, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync(ct);

        var embeddingBytes = EmbeddingToBytes(document.Embedding);
        var metadataJson = JsonSerializer.Serialize(document.Metadata);

        // Upsert to metadata table
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO document_vectors (id, content, embedding, metadata_json)
            VALUES (@id, @content, @embedding, @metadata);
            """;
        cmd.Parameters.AddWithValue("@id", document.Id);
        cmd.Parameters.AddWithValue("@content", document.Content);
        cmd.Parameters.AddWithValue("@embedding", embeddingBytes);
        cmd.Parameters.AddWithValue("@metadata", metadataJson);
        await cmd.ExecuteNonQueryAsync(ct);

        // Upsert to vec table if available
        if (_vecExtensionAvailable)
        {
            await using var vecCmd = connection.CreateCommand();
            vecCmd.CommandText = """
                INSERT OR REPLACE INTO vec_documents (id, embedding)
                VALUES (@id, @embedding);
                """;
            vecCmd.Parameters.AddWithValue("@id", document.Id);
            vecCmd.Parameters.AddWithValue("@embedding", embeddingBytes);
            await vecCmd.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<IReadOnlyList<VectorSearchResult>> SimilaritySearchAsync(
        float[] queryEmbedding, int limit, double minScore, CancellationToken ct)
    {
        if (_vecExtensionAvailable)
            return await VecSearchAsync(queryEmbedding, limit, minScore, ct);
        else
            return await BruteForceSearchAsync(queryEmbedding, limit, minScore, ct);
    }

    private async Task<IReadOnlyList<VectorSearchResult>> VecSearchAsync(
        float[] queryEmbedding, int limit, double minScore, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync(ct);
        connection.LoadExtension("vec0");

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT v.id, v.distance, d.content, d.metadata_json
            FROM vec_documents v
            JOIN document_vectors d ON v.id = d.id
            WHERE v.embedding MATCH @query
            ORDER BY v.distance
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@query", EmbeddingToBytes(queryEmbedding));
        cmd.Parameters.AddWithValue("@limit", limit);

        var results = new List<VectorSearchResult>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var distance = reader.GetDouble(1);
            var score = 1.0 - distance; // Convert distance to similarity
            if (score >= minScore)
            {
                results.Add(new VectorSearchResult
                {
                    Id = reader.GetString(0),
                    Score = score,
                    Content = reader.GetString(2),
                    Metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        reader.GetString(3)) ?? []
                });
            }
        }

        return results;
    }

    private async Task<IReadOnlyList<VectorSearchResult>> BruteForceSearchAsync(
        float[] queryEmbedding, int limit, double minScore, CancellationToken ct)
    {
        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync(ct);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, content, embedding, metadata_json FROM document_vectors";

        var results = new List<VectorSearchResult>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var embedding = BytesToEmbedding((byte[])reader["embedding"]);
            var score = CosineSimilarity(queryEmbedding, embedding);
            if (score >= minScore)
            {
                results.Add(new VectorSearchResult
                {
                    Id = reader.GetString(0),
                    Score = score,
                    Content = reader.GetString(1),
                    Metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        reader.GetString(3)) ?? []
                });
            }
        }

        return results.OrderByDescending(r => r.Score).Take(limit).ToList();
    }

    private static double CosineSimilarity(float[] a, float[] b)
    {
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }

    private static byte[] EmbeddingToBytes(float[] embedding)
    {
        var bytes = new byte[embedding.Length * sizeof(float)];
        Buffer.BlockCopy(embedding, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] BytesToEmbedding(byte[] bytes)
    {
        var floats = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
        return floats;
    }
}

// Models
public class VectorDocument
{
    public string Id { get; set; } = "";
    public string Content { get; set; } = "";
    public float[] Embedding { get; set; } = [];
    public Dictionary<string, string> Metadata { get; set; } = [];
}

public class VectorSearchResult
{
    public string Id { get; set; } = "";
    public double Score { get; set; }
    public string Content { get; set; } = "";
    public Dictionary<string, string> Metadata { get; set; } = [];
}
```
