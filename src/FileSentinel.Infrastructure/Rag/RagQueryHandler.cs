using FluentResults;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Application.Rag;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

public class RagQueryHandler
{
    private readonly ILlmService _llm;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectorStore;
    private readonly IProcessedFileRepository _repository;
    private readonly DataExtractionAgent _extractionAgent;
    private readonly RagOptions _options;
    private readonly ILogger<RagQueryHandler> _logger;

    public RagQueryHandler(
        ILlmService llm,
        IEmbeddingService embedding,
        IVectorStore vectorStore,
        IProcessedFileRepository repository,
        DataExtractionAgent extractionAgent,
        IOptions<RagOptions> options,
        ILogger<RagQueryHandler> logger)
    {
        _llm = llm;
        _embedding = embedding;
        _vectorStore = vectorStore;
        _repository = repository;
        _extractionAgent = extractionAgent;
        _options = options.Value;
        _logger = logger;
    }

    public Task<Result<ChatResponse>> QueryAsync(string userQuery, CancellationToken ct = default)
        => QueryAsync(userQuery, null, ct);

    public async Task<Result<ChatResponse>> QueryAsync(
        string userQuery,
        IReadOnlyList<(string Role, string Text)>? conversationHistory,
        CancellationToken ct = default)
    {
        _logger.LogInformation("RAG query: {Query}", userQuery);

        // Step 1: Classify query intent (Phase 4) and legacy query type
        var queryType = ClassifyQuery(userQuery);
        var queryIntent = _options.EnableQueryPreprocessing
            ? QueryPreprocessor.ClassifyIntent(userQuery)
            : QueryIntent.Search;

        // Parse @file: and #tag directives from query
        var (cleanQuery, targetFiles, targetTags) = ParseQueryDirectives(userQuery);
        var inferredTargets = false;

        if (targetFiles.Count == 0 && targetTags.Count == 0 && ShouldCarryForwardTargets(cleanQuery))
        {
            var (historyFiles, historyTags) = InferTargetsFromHistory(conversationHistory, _options.ConversationTargetLookbackTurns);
            if (historyFiles.Count > 0 || historyTags.Count > 0)
            {
                targetFiles.AddRange(historyFiles);
                targetTags.AddRange(historyTags);
                inferredTargets = true;
            }
        }

        // Phase 4: Clean query for embedding (remove noise words)
        var embeddingQuery = _options.EnableQueryPreprocessing
            ? QueryPreprocessor.CleanQueryForEmbedding(cleanQuery)
            : cleanQuery;
        var retrievalQuery = BuildRetrievalQuery(embeddingQuery, conversationHistory);

        // Phase 4: Extract field hints for direct JSON answers
        var fieldHints = _options.EnableQueryPreprocessing
            ? QueryPreprocessor.ExtractFieldHints(cleanQuery)
            : [];

        // Phase 6: Adaptive weights based on intent
        var (sqlWeight, vectorWeight) = _options.EnableAdaptiveWeights
            ? QueryPreprocessor.GetAdaptiveWeights(queryIntent)
            : (_options.SqlWeight, _options.VectorWeight);

        _logger.LogDebug("Query intent={Intent}, legacyType={QueryType}, sqlW={SqlW:F1}, vecW={VecW:F1}, embQuery={EmbQuery}",
            queryIntent, queryType, sqlWeight, vectorWeight, embeddingQuery);

        var contextParts = new List<string>();
        var sqlFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceDetails = new List<SourceDetail>();
        string? directDataHint = null;

        // Step 2: Load targeted files explicitly if @file: directive used
        if (targetFiles.Count > 0)
        {
            foreach (var targetFile in targetFiles)
            {
                var fileResults = await _repository.FindByFileNameAsync(targetFile, ct);

                if (fileResults.Count == 0)
                {
                    _logger.LogWarning("@file: target '{Target}' found no exact filename matches, falling back to search", targetFile);
                    var searchResults = await _repository.SearchAsync(targetFile, ct);
                    fileResults = searchResults
                        .Where(f => f.OriginalFileName.Contains(targetFile, StringComparison.OrdinalIgnoreCase)
                                    || targetFile.Contains(f.OriginalFileName, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                _logger.LogDebug("@file: target '{Target}' matched {Count} file(s): [{Files}]",
                    targetFile, fileResults.Count,
                    string.Join(", ", fileResults.Select(f => f.OriginalFileName)));

                foreach (var file in fileResults.Take(3))
                {
                    if (!sqlFileNames.Add(file.OriginalFileName)) continue;
                    sourceFileNames.Add(file.OriginalFileName);
                    var dataSource = !string.IsNullOrWhiteSpace(file.StructuredDataJson) && file.StructuredDataJson != "{}"
                        ? "JSONDATA" : "FullExtraction";
                    sourceDetails.Add(new SourceDetail(file.OriginalFileName, dataSource));

                    // Phase 1: Format with query-type awareness (structured data first for factual queries)
                    contextParts.Add(FormatFileContext(file, includeFullExtraction: true, queryIntent: queryIntent, userQuery: cleanQuery));

                    // Phase 1.3: Try direct Q&A pair lookup by number (e.g., "pergunta 22")
                    if (directDataHint == null)
                        directDataHint = TryDirectQALookup(file.StructuredDataJson, cleanQuery);

                    // Phase 1.3b: Try direct JSON answer for @file: + simple factual query
                    if (fieldHints.Count > 0 && directDataHint == null)
                        directDataHint = QueryPreprocessor.TryDirectJsonAnswer(file.StructuredDataJson, fieldHints);
                }
            }
        }

        // Step 3: Load targeted tag files if #tag directive used
        // Use helper agent for multi-document extraction when query is factual/calculation
        if (targetTags.Count > 0)
        {
            var allTagFiles = new List<ProcessedFile>();
            foreach (var tag in targetTags)
            {
                var tagResults = await _repository.GetByTagAsync(tag, ct);
                allTagFiles.AddRange(tagResults.Take(10));
            }

            // Deduplicate
            allTagFiles = allTagFiles
                .GroupBy(f => f.Id)
                .Select(g => g.First())
                .ToList();

            var isExtractionQuery = queryIntent is QueryIntent.FactualLookup or QueryIntent.Calculate or QueryIntent.ListItems;

            if (allTagFiles.Count > 1 && isExtractionQuery)
            {
                // Use helper agent to extract compact data from multiple documents
                _logger.LogInformation("Using DataExtractionAgent for {Count} tagged documents", allTagFiles.Count);
                var extractionResult = await _extractionAgent.ExtractFromDocumentsAsync(cleanQuery, allTagFiles, ct);

                foreach (var file in allTagFiles)
                {
                    if (!sqlFileNames.Add(file.OriginalFileName)) continue;
                    sourceFileNames.Add(file.OriginalFileName);
                    var dataSource = !string.IsNullOrWhiteSpace(file.StructuredDataJson) && file.StructuredDataJson != "{}"
                        ? "JSONDATA" : "FullExtraction";
                    sourceDetails.Add(new SourceDetail(file.OriginalFileName, dataSource));
                }

                if (extractionResult.IsSuccess)
                {
                    var extraction = extractionResult.Value;
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("[Helper Agent Extracted Data]");
                    sb.AppendLine($"Confidence: {extraction.Confidence}");
                    sb.AppendLine();
                    foreach (var item in extraction.Items)
                    {
                        sb.AppendLine($"  {item.DocumentName}: {item.ExtractedData}");
                        if (!string.IsNullOrWhiteSpace(item.Notes))
                            sb.AppendLine($"    Note: {item.Notes}");
                    }
                    contextParts.Add(sb.ToString());

                    // Use the extraction confidence as our base confidence
                    directDataHint ??= extraction.Summary;
                }
                else
                {
                    // Fallback: add raw file context
                    _logger.LogWarning("DataExtractionAgent failed, falling back to raw context");
                    foreach (var file in allTagFiles)
                    {
                        if (sqlFileNames.Contains(file.OriginalFileName))
                            contextParts.Add(FormatFileContext(file, includeFullExtraction: true, queryIntent: queryIntent, userQuery: cleanQuery));
                    }
                }
            }
            else
            {
                // Single file or non-extraction query: use direct context
                // Use compact mode for additional files to prevent context overflow with multiple tagged docs
                var tagFileCount = 0;
                foreach (var file in allTagFiles)
                {
                    if (!sqlFileNames.Add(file.OriginalFileName)) continue;
                    sourceFileNames.Add(file.OriginalFileName);
                    var dataSource = !string.IsNullOrWhiteSpace(file.StructuredDataJson) && file.StructuredDataJson != "{}"
                        ? "JSONDATA" : "FullExtraction";
                    sourceDetails.Add(new SourceDetail(file.OriginalFileName, dataSource));

                    // For multiple tagged files: first file gets full context, rest get compact
                    var useCompact = tagFileCount > 0 && allTagFiles.Count > 2;
                    contextParts.Add(FormatFileContext(file, includeFullExtraction: true, queryIntent: queryIntent,
                        userQuery: cleanQuery, compactMode: useCompact));

                    tagFileCount++;

                    // Stop adding if context budget exceeded
                    var currentContextChars = contextParts.Sum(p => p.Length);
                    var maxContextChars = _options.MaxContextTokens * 4;
                    if (currentContextChars > maxContextChars)
                    {
                        _logger.LogDebug("Tag context budget reached ({CurrentChars} chars), stopping", currentContextChars);
                        break;
                    }
                }
            }
        }

        // Step 4: SQL search for metadata (unless fully targeted)
        var sqlCandidates = new List<(ProcessedFile File, double BaseScore)>();
        if (queryType is QueryType.Metadata or QueryType.Hybrid && targetFiles.Count == 0 && targetTags.Count == 0)
        {
            var sqlResults = await _repository.SearchAsync(cleanQuery, ct);
            var rank = 0;
            foreach (var file in sqlResults.Take(20))
            {
                sqlCandidates.Add((file, sqlWeight / (60.0 + rank + 1)));
                rank++;
            }
        }

        // Step 5: Vector search for semantic content
        var vectorCandidates = new List<(ProcessedFile File, double BaseScore)>();
        if ((queryType is QueryType.Semantic or QueryType.Hybrid) && targetFiles.Count == 0)
        {
            var embedResult = await _embedding.GenerateEmbeddingAsync(retrievalQuery, ct);
            if (embedResult.IsSuccess)
            {
                var vectorResults = await _vectorStore.SimilaritySearchAsync(
                    embedResult.Value, _options.MaxRetrievedDocuments * 3, _options.MinSimilarityScore, ct);

                // When tags are targeted, filter to only tagged files
                if (targetTags.Count > 0)
                    vectorResults = vectorResults.Where(vr =>
                    {
                        vr.Metadata.TryGetValue("fileName", out var fn);
                        return !string.IsNullOrWhiteSpace(fn) && sqlFileNames.Contains(fn);
                    }).ToList();

                // Group chunks by file, keeping best-scoring chunks per file
                var chunksByFile = vectorResults
                    .Where(vr =>
                    {
                        vr.Metadata.TryGetValue("fileName", out var fn);
                        return string.IsNullOrWhiteSpace(fn) || !sqlFileNames.Contains(fn);
                    })
                    .GroupBy(vr => vr.Metadata.GetValueOrDefault("fileName", "") is { Length: > 0 } fn ? fn : vr.Id)
                    .OrderByDescending(g => g.Max(vr => vr.Score))
                    .Take(_options.MaxRetrievedDocuments);

                foreach (var fileGroup in chunksByFile)
                {
                    var fileName = fileGroup.Key;
                    var topChunks = fileGroup
                        .OrderByDescending(vr => vr.Score)
                        .Take(3) // Top-3 cap: small models degrade with too much context
                        .OrderBy(vr =>
                        {
                            vr.Metadata.TryGetValue("chunkIndex", out var idx);
                            return int.TryParse(idx, out var n) ? n : 0;
                        })
                        .ToList();

                    var bestScore = topChunks.Max(c => c.Score);

                    // Try to find the ProcessedFile in DB for re-ranking metadata
                    var fileId = topChunks.FirstOrDefault()?.Metadata.GetValueOrDefault("fileId");
                    ProcessedFile? dbFile = null;
                    if (Guid.TryParse(fileId, out var fid))
                        dbFile = await _repository.GetByIdAsync(fid, ct);

                    if (dbFile != null)
                    {
                        vectorCandidates.Add((dbFile, vectorWeight * bestScore));
                    }
                    else
                    {
                        // No DB file found — format from vector chunks directly
                        sourceFileNames.Add(fileName);
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine($"[Vector:{fileName}] (best score: {bestScore:F2})");
                        foreach (var chunk in topChunks)
                        {
                            var content = chunk.Content.Length > 1500 ? chunk.Content[..1500] : chunk.Content;
                            chunk.Metadata.TryGetValue("chunkIndex", out var chunkIdx);
                            chunk.Metadata.TryGetValue("chunkType", out var chunkType);

                            // Format Q&A pair chunks in structured Q/A format for better LLM comprehension
                            if (chunkType == ChunkType.QAPair.ToString())
                            {
                                sb.AppendLine(FormatQAPairChunk(content));
                            }
                            else
                            {
                                sb.AppendLine($"  --- Chunk {chunkIdx ?? "?"} ---");
                                sb.AppendLine($"  {content}");
                            }
                        }
                        contextParts.Add(sb.ToString());
                    }
                }
            }
        }

        // Step 5b: RRF merge SQL + Vector candidates
        if (sqlCandidates.Count > 0 || vectorCandidates.Count > 0)
        {
            var mergedScores = new Dictionary<Guid, (ProcessedFile File, double Score)>();

            foreach (var (file, score) in sqlCandidates)
            {
                if (mergedScores.TryGetValue(file.Id, out var existing))
                    mergedScores[file.Id] = (file, existing.Score + score);
                else
                    mergedScores[file.Id] = (file, score);
            }

            foreach (var (file, score) in vectorCandidates)
            {
                if (mergedScores.TryGetValue(file.Id, out var existing))
                    mergedScores[file.Id] = (file, existing.Score + score);
                else
                    mergedScores[file.Id] = (file, score);
            }

            var merged = mergedScores.Values
                .Select(v => (v.File, BaseScore: v.Score))
                .ToList();

            // Phase 5: Heuristic re-ranking
            var ranked = _options.EnableReRanking
                ? HeuristicReRanker.ReRank(cleanQuery, queryIntent, merged)
                : merged.OrderByDescending(m => m.BaseScore).Select(m => (m.File, Score: m.BaseScore)).ToList();

            foreach (var (file, _) in ranked.Take(_options.MaxRetrievedDocuments))
            {
                if (!sqlFileNames.Add(file.OriginalFileName)) continue;
                sourceFileNames.Add(file.OriginalFileName);
                var dataSource = !string.IsNullOrWhiteSpace(file.StructuredDataJson) && file.StructuredDataJson != "{}"
                    ? "JSONDATA" : "VectorSearch";
                sourceDetails.Add(new SourceDetail(file.OriginalFileName, dataSource));

                // Context budget: use compact mode for additional files to prevent overflow
                var currentContextChars = contextParts.Sum(p => p.Length);
                var maxContextChars = _options.MaxContextTokens * 4; // rough chars-to-tokens ratio
                var useCompact = currentContextChars > maxContextChars / 2; // compact after half budget used

                contextParts.Add(FormatFileContext(file, queryIntent: queryIntent, userQuery: cleanQuery, compactMode: useCompact));

                // Stop adding files if we've exceeded the context budget
                if (contextParts.Sum(p => p.Length) > maxContextChars)
                {
                    _logger.LogDebug("Context budget reached ({CurrentChars} chars), stopping file addition", contextParts.Sum(p => p.Length));
                    break;
                }

                // Try direct Q&A lookup for FAQ files found via search
                if (directDataHint == null)
                    directDataHint = TryDirectQALookup(file.StructuredDataJson, cleanQuery);
            }
        }

        _logger.LogInformation(
            "RAG retrieved {SourceCount} sources for {QueryType}/{Intent}. InferredTargets={InferredTargets}; files=[{Files}]; tags=[{Tags}]; sources=[{Sources}]",
            sourceFileNames.Count > 0 ? sourceFileNames.Count : contextParts.Count,
            queryType, queryIntent,
            inferredTargets,
            string.Join(", ", targetFiles),
            string.Join(", ", targetTags),
            string.Join(", ", sourceFileNames));

        // Step 6: Build conversation-aware prompt and generate response
        var context = contextParts.Count > 0
            ? string.Join("\n\n---\n\n", contextParts)
            : "No relevant documents found in the database.";

        var historyContext = BuildHistoryContext(conversationHistory);

        var systemPrompt = BuildSystemPrompt(context, historyContext, queryType, queryIntent,
            targetFiles, targetTags, inferredTargets, directDataHint, _options.SystemPromptAddendum);

        // Log comprehensive token estimates for debugging context overflow
        var totalPromptChars = systemPrompt.Length + cleanQuery.Length;
        var estimatedTokens = totalPromptChars / 4; // ~4 chars per token estimate
        _logger.LogInformation(
            "RAG prompt: systemPrompt={SystemChars}ch, context={ContextChars}ch, query={QueryChars}ch, total={TotalChars}ch (~{EstTokens} tokens). DirectHint={HasHint}. Per-source: [{Sizes}]",
            systemPrompt.Length, context.Length, cleanQuery.Length,
            totalPromptChars, estimatedTokens,
            directDataHint != null,
            string.Join(", ", contextParts.Select((p, i) => $"{i}:{p.Length}ch")));

        if (estimatedTokens > 6000)
            _logger.LogWarning("RAG prompt may exceed model context window: ~{Tokens} tokens estimated (num_ctx should be >= {Needed})",
                estimatedTokens, estimatedTokens + 512);

        var result = await _llm.GenerateAsync(systemPrompt, cleanQuery, _options.ChatTemperature, ct);
        if (result.IsFailed)
            return result.ToResult<ChatResponse>();

        // Strip think tags from response
        var answer = System.Text.RegularExpressions.Regex.Replace(
            result.Value, @"<think>[\s\S]*?</think>", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // Compute confidence level
        var confidence = ComputeConfidence(directDataHint, sourceDetails, contextParts.Count, queryIntent);

        return Result.Ok(new ChatResponse(
            answer,
            sourceFileNames.Count > 0 ? sourceFileNames.Count : contextParts.Count,
            queryType.ToString(),
            sourceFileNames.OrderBy(name => name).ToList(),
            confidence,
            sourceDetails));
    }

    /// <summary>
    /// Compute confidence level based on data sources and query characteristics.
    /// High = direct JSONDATA match; Medium = inferred from partial data; Low = weak semantic match.
    /// </summary>
    private static string ComputeConfidence(
        string? directDataHint,
        IReadOnlyList<SourceDetail> sourceDetails,
        int contextPartCount,
        QueryIntent queryIntent)
    {
        // Direct JSON data match = High confidence
        if (!string.IsNullOrEmpty(directDataHint))
            return "High";

        // No sources at all = Low
        if (sourceDetails.Count == 0 && contextPartCount == 0)
            return "Low";

        // All sources have JSONDATA = High for factual queries
        var jsonSources = sourceDetails.Count(s => s.DataSource == "JSONDATA");
        if (jsonSources > 0 && queryIntent is QueryIntent.FactualLookup or QueryIntent.Calculate)
            return "High";

        // Some JSON sources or targeted search = Medium-High
        if (jsonSources > 0)
            return "Medium";

        // Only vector/text sources
        if (sourceDetails.Count > 0)
            return "Medium";

        return "Low";
    }

    /// <summary>
    /// Phase 1: Format file context with structured data FIRST for factual queries.
    /// Uses visual markers so the LLM prioritizes JSON data over raw text.
    /// For FAQ documents with many Q&A pairs, filters to the most relevant ones to avoid context overflow.
    /// When compactMode=true, only includes structured JSON + summary (no raw text) to save context budget.
    /// </summary>
    private static string FormatFileContext(ProcessedFile file, bool includeFullExtraction = false,
        QueryIntent queryIntent = QueryIntent.Search, string? userQuery = null, bool compactMode = false)
    {
        var tags = string.Join(", ", file.Tags.Select(t => t.Name));
        var structured = TryPrettyPrintJson(file.StructuredDataJson);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[DB] File: {file.OriginalFileName}");
        sb.AppendLine($"  Type: {file.DocumentType} | Tags: {tags}");
        sb.AppendLine($"  Summary: {file.Summary}");

        // Phase 1: For factual/calculation queries, put structured data FIRST with visual markers
        var isFactualQuery = queryIntent is QueryIntent.FactualLookup or QueryIntent.Calculate
            or QueryIntent.ListItems;

        // Check if this is a FAQ document with structured Q&A pairs
        var hasFaqQAPairs = false;
        int totalQAPairs = 0;
        if (!string.IsNullOrEmpty(file.StructuredDataJson) && file.StructuredDataJson != "{}")
        {
            try
            {
                using var jsonDoc = System.Text.Json.JsonDocument.Parse(file.StructuredDataJson);
                if (jsonDoc.RootElement.TryGetProperty("qa_pairs", out var arr)
                    && arr.ValueKind == System.Text.Json.JsonValueKind.Array
                    && arr.GetArrayLength() > 0)
                {
                    hasFaqQAPairs = true;
                    totalQAPairs = arr.GetArrayLength();
                }
            }
            catch { /* ignore parse errors */ }
        }

        if (hasFaqQAPairs)
        {
            // FAQ document: format Q&A pairs, filtered by relevance for large sets
            sb.AppendLine();
            sb.AppendLine("  ═══ Q&A PAIRS (PRIMARY SOURCE — match user's question to the closest Q below) ═══");
            try
            {
                using var jsonDoc = System.Text.Json.JsonDocument.Parse(file.StructuredDataJson);
                var pairs = jsonDoc.RootElement.GetProperty("qa_pairs");

                // Build list of all Q&A pairs with their original index
                var allPairs = new List<(int Index, string Q, string A, int Page)>();
                foreach (var pair in pairs.EnumerateArray())
                {
                    var q = pair.TryGetProperty("q", out var qp) ? qp.GetString() ?? "" : "";
                    var a = pair.TryGetProperty("a", out var ap) ? ap.GetString() ?? "" : "";
                    var page = pair.TryGetProperty("page", out var pp) ? pp.GetInt32() : 0;
                    if (!string.IsNullOrWhiteSpace(q))
                        allPairs.Add((allPairs.Count + 1, q, a, page));
                }

                const int maxPairsToShow = 15;

                IEnumerable<(int Index, string Q, string A, int Page)> selectedPairs;
                if (allPairs.Count <= maxPairsToShow || string.IsNullOrWhiteSpace(userQuery))
                {
                    selectedPairs = allPairs;
                }
                else
                {
                    // Score each pair by relevance to the query and take top N
                    selectedPairs = ScoreAndSelectQAPairs(allPairs, userQuery, maxPairsToShow);
                    sb.AppendLine($"  (Showing {maxPairsToShow} most relevant of {totalQAPairs} total Q&A pairs)");
                }

                foreach (var (idx, q, a, page) in selectedPairs)
                {
                    sb.AppendLine($"  Q{idx} (página {page}): {q}");
                    sb.AppendLine($"  A{idx}: {a}");
                    sb.AppendLine();
                }
            }
            catch { /* fallback below */ }
            sb.AppendLine("  ═══════════════════════════════════════════════════════════════════════════════");
        }
        else if (!string.IsNullOrEmpty(structured))
        {
            if (isFactualQuery)
            {
                sb.AppendLine();
                sb.AppendLine("  ╔══ STRUCTURED DATA (PRIMARY SOURCE — use for amounts, dates, entities) ══╗");
                foreach (var line in structured.Split('\n'))
                    sb.AppendLine($"  ║ {line}");
                sb.AppendLine("  ╚══════════════════════════════════════════════════════════════════════════╝");
            }
            else
            {
                sb.AppendLine($"  Structured Data (JSON — examine ALL fields and nested arrays):");
                foreach (var line in structured.Split('\n'))
                    sb.AppendLine($"  {line}");
            }
        }

        // Include full extraction for targeted queries to provide richer context
        // Skip raw text in compact mode — structured data is sufficient for bills/invoices
        // For FAQ docs with structured Q&A, cap aggressively — the Q&A pairs above ARE the answer
        var hasGoodStructuredData = !string.IsNullOrEmpty(structured) && structured.Length > 20;
        var isBillOrInvoice = file.DocumentType is "Bill" or "Invoice" or "Receipt";

        if (includeFullExtraction && !compactMode && !string.IsNullOrWhiteSpace(file.FullExtraction))
        {
            var extraction = file.FullExtraction;

            // Cap raw text based on document type and query intent
            // Bills/invoices with good JSON: minimal raw text (JSON has the answer)
            // FAQ: minimal (Q&A pairs above)
            // Other docs: more generous
            var maxChars = hasFaqQAPairs ? 3000
                : (isBillOrInvoice && hasGoodStructuredData) ? 2000
                : isFactualQuery ? 4000
                : 12000;
            if (extraction.Length > maxChars)
                extraction = extraction[..maxChars] + "\n  [... truncated]";

            if (hasFaqQAPairs)
            {
                sb.AppendLine();
                sb.AppendLine("  ── Raw Document Text (reference only — use Q&A pairs above as primary source) ──");
            }
            else if (isFactualQuery || isBillOrInvoice)
            {
                sb.AppendLine();
                sb.AppendLine("  ── Supporting Document Text (secondary — use Structured Data above for amounts) ──");
            }
            else
            {
                sb.AppendLine($"  Full Document Text:");
            }
            sb.AppendLine($"  {extraction}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parse @file:name and #tag directives from the user query.
    /// Returns (cleanQuery, targetFiles, targetTags).
    /// </summary>
    public static (string CleanQuery, List<string> TargetFiles, List<string> TargetTags) ParseQueryDirectives(string query)
    {
        var targetFiles = new List<string>();
        var targetTags = new List<string>();
        var cleanQuery = query;

        // Extract @file:filename patterns.
        // Supports:
        // - @file:invoice.pdf
        // - @file:"T. Informática.docx"
        // - @file:T. Informática.docx
        var fileMatches = System.Text.RegularExpressions.Regex.Matches(
            query,
            @"@file:(?:""(?<quoted>[^""]+)""|(?<file>.+?\.(?:pdf|docx|xlsx|xls|txt|md|json|xml|html|log|cs|js|ts|py|java|cpp|c|h|yaml|yml|jpg|jpeg|png|gif|bmp|webp|tiff|tif))|(?<bare>\S+))(?=\s|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (System.Text.RegularExpressions.Match match in fileMatches)
        {
            var fileName = match.Groups["quoted"].Success
                ? match.Groups["quoted"].Value
                : match.Groups["file"].Success
                    ? match.Groups["file"].Value
                    : match.Groups["bare"].Value;

            if (!string.IsNullOrWhiteSpace(fileName))
                targetFiles.Add(fileName.Trim());

            cleanQuery = cleanQuery.Replace(match.Value, "").Trim();
        }

        // Extract #tag patterns  
        var tagMatches = System.Text.RegularExpressions.Regex.Matches(query, @"#(\w[\w-]*)");
        foreach (System.Text.RegularExpressions.Match match in tagMatches)
        {
            targetTags.Add(match.Groups[1].Value);
            cleanQuery = cleanQuery.Replace(match.Value, "").Trim();
        }

        if (string.IsNullOrWhiteSpace(cleanQuery))
            cleanQuery = query; // fallback: don't strip everything

        return (cleanQuery, targetFiles, targetTags);
    }

    /// <summary>
    /// Build conversation history with token-aware truncation.
    /// Uses ~4 chars/token estimate. Keeps newest turns, drops oldest first.
    /// Never truncates the most recent assistant response (it's the most contextually relevant).
    /// </summary>
    private string BuildHistoryContext(IReadOnlyList<(string Role, string Text)>? conversationHistory)
    {
        if (conversationHistory is not { Count: > 0 })
            return "";

        // Token budget for conversation history (~25% of max context)
        var maxHistoryTokens = _options.MaxContextTokens / 4;
        var maxHistoryChars = maxHistoryTokens * 4; // ~4 chars per token estimate

        var recentTurns = conversationHistory
            .Take(conversationHistory.Count - 1) // Exclude current query
            .TakeLast(8) // Last 4 exchanges max
            .ToList();

        if (recentTurns.Count == 0)
            return "";

        // Build from newest to oldest, tracking character budget
        var lines = new List<string>();
        var totalChars = 0;

        for (int i = recentTurns.Count - 1; i >= 0; i--)
        {
            var turn = recentTurns[i];
            var text = turn.Text;

            // Smart truncation: keep more of recent turns, less of older ones
            var isRecentTurn = i >= recentTurns.Count - 2;
            var maxTurnChars = isRecentTurn ? 800 : 300;

            if (text.Length > maxTurnChars)
            {
                // Truncate keeping the beginning (most informative part)
                text = text[..maxTurnChars] + " [...]";
            }

            var line = turn.Role == "user" ? $"User: {text}" : $"Assistant: {text}";

            if (totalChars + line.Length > maxHistoryChars)
                break; // Budget exceeded — stop adding older turns

            lines.Insert(0, line); // Insert at beginning to maintain order
            totalChars += line.Length;
        }

        return string.Join("\n", lines);
    }

    private static string BuildSystemPrompt(string context, string historyContext, QueryType queryType,
        QueryIntent queryIntent,
        List<string>? targetFiles = null, List<string>? targetTags = null, bool inferredTargets = false,
        string? directDataHint = null, string? systemPromptAddendum = null)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine("You are File Sentinel's AI assistant — a precise, concise document analysis companion.");
        sb.AppendLine();

        // Time context injection (Igor pattern) — enables relative date reasoning
        sb.AppendLine("CURRENT DATE/TIME:");
        sb.AppendLine($"  {DateTime.Now:dddd, yyyy-MM-dd HH:mm}");
        sb.AppendLine();

        sb.AppendLine("CORE RULES:");
        sb.AppendLine("1. Use ONLY the provided document context. NEVER fabricate, infer, or speculate beyond what is explicitly present.");
        sb.AppendLine("2. If information is NOT in the sources, say \"This information is not available in the documents.\" — do NOT fill gaps with general knowledge.");
        sb.AppendLine("3. Be CONCISE. Give short, direct answers. No preamble, no filler, no repetition of the question, no conclusions.");
        sb.AppendLine("4. Respond in the SAME LANGUAGE the user used in their question.");
        sb.AppendLine("5. Do NOT include <think> tags, reasoning blocks, or phrases like \"Great question!\", \"Let me help\", \"Based on my analysis\", \"In conclusion\".");
        sb.AppendLine("6. NEVER add your own interpretation, opinion, or commentary. Only state what the document says.");
        sb.AppendLine();

        sb.AppendLine("DATA PRIORITY (strict hierarchy):");
        sb.AppendLine("1. STRUCTURED DATA (JSONDATA) — always use as PRIMARY source of truth for amounts, dates, entities, totals.");
        sb.AppendLine("2. Summary — use as secondary source if JSON is incomplete.");
        sb.AppendLine("3. Full Document Text — use as fallback ONLY if structured data and summary lack the answer.");
        sb.AppendLine("Do NOT re-extract values from raw text when structured data already has the answer.");
        sb.AppendLine();

        sb.AppendLine("RESPONSE FORMAT:");
        sb.AppendLine("- Cite file names: e.g., \"In EDP_20230626.pdf: total = 120.50€\"");
        sb.AppendLine("- Include currency symbols with amounts.");
        sb.AppendLine("- For calculations: show extracted values and math step by step.");
        sb.AppendLine("- When Structured Data has ARRAYS (line_items, skills, etc.), list each entry. Do NOT summarize arrays.");
        sb.AppendLine("- When asking for \"more details\", expand ONLY using data from the documents. Never introduce external knowledge.");
        sb.AppendLine();

        // Q&A pair guidance — when context contains Q/A formatted pairs
        if (context.Contains("Q&A PAIRS (PRIMARY SOURCE"))
        {
            sb.AppendLine("Q&A DOCUMENT HANDLING — STRICT RULES:");
            sb.AppendLine("- The context contains numbered Question/Answer pairs extracted from the document (Q1/A1, Q2/A2, etc.).");
            sb.AppendLine("- Find the Q entry that best matches the user's question. Use its A entry as the answer.");
            sb.AppendLine("- ALWAYS cite the source: \"(Q{number}, página {page})\" at the end.");
            sb.AppendLine("- Give ONLY the answer from the document. Do NOT add conclusions, explanations, interpretations, or personal commentary.");
            sb.AppendLine("- Do NOT rephrase or expand the answer. Quote or paraphrase the A entry directly.");
            sb.AppendLine("- If the user's question matches multiple Q entries, list each match with its Q number and page.");
            sb.AppendLine("- If no Q entry matches, say \"Nenhuma pergunta correspondente encontrada no documento.\"");
            sb.AppendLine();
        }
        else if (context.Contains("Q:") && context.Contains("A:"))
        {
            sb.AppendLine("Q&A DOCUMENT HANDLING:");
            sb.AppendLine("- The context contains Question/Answer pairs from the document.");
            sb.AppendLine("- Match the user's question to the most relevant Q: entry and use its A: as the answer.");
            sb.AppendLine("- Quote the original Q&A pair when relevant. Cite the question number if available.");
            sb.AppendLine();
        }

        // Phase 1: Factual query emphasis — guide LLM to use structured data for amounts
        if (queryIntent is QueryIntent.FactualLookup or QueryIntent.Calculate or QueryIntent.ListItems)
        {
            sb.AppendLine("FACTUAL QUERY — STRICT MODE:");
            sb.AppendLine("  The STRUCTURED DATA section (marked with ╔══╗) contains pre-extracted, verified data.");
            sb.AppendLine("  You MUST answer from structured data first. Only use raw text if structured data is missing the field.");
            sb.AppendLine("  You will be penalized for providing information not found in the structured data or documents.");
            sb.AppendLine();
        }

        // Phase 1.3: Direct data hint — inject the pre-extracted answer
        if (!string.IsNullOrEmpty(directDataHint))
        {
            sb.AppendLine("DIRECT DATA MATCH:");
            sb.AppendLine($"  Pre-extracted answer: {directDataHint}");
            sb.AppendLine("  Use this value directly. Do NOT re-derive from raw text.");
            sb.AppendLine();
        }

        sb.AppendLine("SELF-CHECK: Verify your answer uses ALL relevant documents and that every claim is traceable to the provided context.");

        // Indicate targeted search context
        if (targetFiles is { Count: > 0 } || targetTags is { Count: > 0 })
        {
            sb.AppendLine();
            sb.Append("TARGETED SEARCH: The user is specifically asking about ");
            if (targetFiles is { Count: > 0 })
                sb.Append($"file(s): {string.Join(", ", targetFiles)} ");
            if (targetTags is { Count: > 0 })
                sb.Append($"tag(s): {string.Join(", ", targetTags)} ");
            sb.AppendLine("— answer ONLY based on content from these files/tags. Do NOT mix in information from other documents.");
        }

        if (inferredTargets)
        {
            sb.AppendLine();
            sb.AppendLine("CONVERSATION FOCUS: These file/tag targets were carried forward from earlier user turns. Treat this as a follow-up unless the current question clearly widens the scope.");
        }

        if (!string.IsNullOrWhiteSpace(systemPromptAddendum))
        {
            sb.AppendLine();
            sb.AppendLine("CUSTOM CHAT INSTRUCTIONS:");
            sb.AppendLine(systemPromptAddendum.Trim());
        }

        if (!string.IsNullOrEmpty(historyContext))
        {
            sb.AppendLine();
            sb.AppendLine("CONVERSATION HISTORY:");
            sb.AppendLine(historyContext);
        }

        sb.AppendLine();
        sb.AppendLine("DOCUMENT CONTEXT:");
        sb.AppendLine(context);

        return sb.ToString();
    }

    private static (List<string> Files, List<string> Tags) InferTargetsFromHistory(
        IReadOnlyList<(string Role, string Text)>? conversationHistory,
        int lookbackTurns)
    {
        if (conversationHistory is not { Count: > 1 })
            return ([], []);

        var previousUserTurns = conversationHistory
            .Take(conversationHistory.Count - 1)
            .Where(turn => string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase))
            .TakeLast(lookbackTurns)
            .Reverse();

        foreach (var turn in previousUserTurns)
        {
            var (_, files, tags) = ParseQueryDirectives(turn.Text);
            if (files.Count > 0 || tags.Count > 0)
                return (files, tags);
        }

        return ([], []);
    }

    private static bool ShouldCarryForwardTargets(string cleanQuery)
    {
        if (string.IsNullOrWhiteSpace(cleanQuery))
            return false;

        var lower = cleanQuery.ToLowerInvariant();
        if (lower.Contains("@file:") || lower.Contains('#'))
            return false;

        if (lower.Contains("how many") || lower.Contains("list all") || lower.Contains("show me")
            || lower.Contains("which files") || lower.Contains("all files") || lower.Contains("all documents")
            || lower.Contains("todos") || lower.Contains("todas") || lower.Contains("documentos")
            || lower.Contains("ficheiros") || lower.Contains("faturas") || lower.Contains("contas"))
            return false;

        if (lower.Contains(" invoices") || lower.StartsWith("invoices") || lower.Contains(" bills")
            || lower.Contains(" receipts") || lower.Contains(" documents") || lower.Contains(" files"))
            return false;

        return true;
    }

    private static string BuildRetrievalQuery(string cleanQuery,
        IReadOnlyList<(string Role, string Text)>? conversationHistory)
    {
        if (conversationHistory is not { Count: > 1 } || !ShouldExpandRetrievalQuery(cleanQuery))
            return cleanQuery;

        var priorUserQueries = conversationHistory
            .Take(conversationHistory.Count - 1)
            .Where(turn => string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase))
            .TakeLast(2)
            .Select(turn => ParseQueryDirectives(turn.Text).CleanQuery.Trim())
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (priorUserQueries.Count == 0)
            return cleanQuery;

        priorUserQueries.Add(cleanQuery);
        return string.Join(" | ", priorUserQueries.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static bool ShouldExpandRetrievalQuery(string cleanQuery)
    {
        if (string.IsNullOrWhiteSpace(cleanQuery))
            return false;

        var wordCount = cleanQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return wordCount <= 8 || cleanQuery.Length <= 60;
    }

    private static string TryPrettyPrintJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return "";

        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            return JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            return json;
        }
    }

    private static QueryType ClassifyQuery(string query)
    {
        var lower = query.ToLowerInvariant();

        // Semantic queries first — check before math since "summarize" contains "sum"
        if (lower.Contains("summarize") || lower.Contains("explain") || lower.Contains("what does")
            || lower.Contains("tell me about") || lower.Contains("content of") || lower.Contains("describe")
            || lower.Contains("compare") || lower.Contains("difference"))
            return QueryType.Semantic;

        // Math/calculation queries — always need data, use hybrid
        if (lower.Contains("sum") || lower.Contains("total") || lower.Contains("add up")
            || lower.Contains("calculate") || lower.Contains("how much")
            || lower.Contains("average") || lower.Contains("cost"))
            return QueryType.Hybrid;

        // Metadata queries: count, list, find by name/type/date
        if (lower.Contains("how many") || lower.Contains("count") || lower.Contains("list all")
            || lower.Contains("show me") || lower.Contains("find") || lower.Contains("which files")
            || lower.Contains("latest") || lower.Contains("recent") || lower.Contains("oldest"))
            return QueryType.Metadata;

        return QueryType.Hybrid;
    }

    /// <summary>
    /// Format a Q&A pair chunk in structured Q/A format for better LLM comprehension.
    /// Small models follow explicit Q/A patterns better than raw text blocks.
    /// </summary>
    private static string FormatQAPairChunk(string content)
    {
        // Content is already in "Question: ...\nAnswer: ..." format from chunking
        // Reformat to clean Q/A pattern for prompt injection
        var sb = new System.Text.StringBuilder();
        var lines = content.Split('\n');
        var inAnswer = false;

        foreach (var line in lines)
        {
            if (line.StartsWith("Question:", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"  Q: {line[9..].Trim()}");
                inAnswer = false;
            }
            else if (line.StartsWith("Answer:", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"  A: {line[7..].Trim()}");
                inAnswer = true;
            }
            else if (inAnswer && !string.IsNullOrWhiteSpace(line))
            {
                sb.AppendLine($"     {line.Trim()}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Try to directly look up a Q&A pair by number from the structured JSON.
    /// If user asks "pergunta 22" or "question 22", extract Q22 directly without LLM.
    /// Also supports text-based matching: if the user's query closely matches a Q entry, return it.
    /// </summary>
    internal static string? TryDirectQALookup(string? structuredJson, string userQuery)
    {
        if (string.IsNullOrWhiteSpace(structuredJson) || structuredJson == "{}")
            return null;

        try
        {
            using var jsonDoc = System.Text.Json.JsonDocument.Parse(structuredJson);
            if (!jsonDoc.RootElement.TryGetProperty("qa_pairs", out var pairs)
                || pairs.ValueKind != System.Text.Json.JsonValueKind.Array
                || pairs.GetArrayLength() == 0)
                return null;

            var queryLower = userQuery.ToLowerInvariant();

            if (IsFaqCountQuery(queryLower))
            {
                var totalQuestions = jsonDoc.RootElement.TryGetProperty("total_questions", out var totalProp)
                    && totalProp.TryGetInt32(out var total)
                        ? total
                        : pairs.GetArrayLength();

                return queryLower.Contains("pergunta", StringComparison.Ordinal)
                    ? $"O documento contém {totalQuestions} perguntas."
                    : $"The document contains {totalQuestions} question-answer pairs.";
            }

            // Check if user is asking by Q number
            var numberMatch = System.Text.RegularExpressions.Regex.Match(
                queryLower, @"(?:pergunta|question|q|número|numero|n[.º]?)\s*(\d+)");
            if (numberMatch.Success)
            {
                var requestedNum = int.Parse(numberMatch.Groups[1].Value);
                var index = 0;
                foreach (var pair in pairs.EnumerateArray())
                {
                    index++;
                    if (index == requestedNum)
                    {
                        var q = pair.TryGetProperty("q", out var qp) ? qp.GetString() ?? "" : "";
                        var a = pair.TryGetProperty("a", out var ap) ? ap.GetString() ?? "" : "";
                        var page = pair.TryGetProperty("page", out var pp) ? pp.GetInt32() : 0;
                        return $"Q{requestedNum} (página {page}): {q}\nA{requestedNum}: {a}";
                    }
                }
            }

            // Check if user query text closely matches a Q entry (substring containment)
            // Only for queries > 15 chars (to avoid false positives on short queries)
            if (queryLower.Length > 15)
            {
                var index = 0;
                foreach (var pair in pairs.EnumerateArray())
                {
                    index++;
                    var q = pair.TryGetProperty("q", out var qp) ? qp.GetString() ?? "" : "";
                    var qLower = q.ToLowerInvariant();

                    // Query contains the Q text or Q text contains the query
                    if (qLower.Length > 10 && (qLower.Contains(queryLower) || queryLower.Contains(qLower)))
                    {
                        var a = pair.TryGetProperty("a", out var ap) ? ap.GetString() ?? "" : "";
                        var page = pair.TryGetProperty("page", out var pp) ? pp.GetInt32() : 0;
                        return $"Q{index} (página {page}): {q}\nA{index}: {a}";
                    }
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsFaqCountQuery(string queryLower)
        => queryLower.Contains("how many questions", StringComparison.Ordinal)
           || queryLower.Contains("number of questions", StringComparison.Ordinal)
           || queryLower.Contains("total questions", StringComparison.Ordinal)
           || queryLower.Contains("quantas perguntas", StringComparison.Ordinal)
           || queryLower.Contains("número de perguntas", StringComparison.Ordinal)
           || queryLower.Contains("numero de perguntas", StringComparison.Ordinal)
           || queryLower.Contains("total de perguntas", StringComparison.Ordinal);

    /// <summary>
    /// Score Q&A pairs by relevance to the user query and select the top N.
    /// Uses simple word overlap + number matching + substring matching.
    /// </summary>
    internal static List<(int Index, string Q, string A, int Page)> ScoreAndSelectQAPairs(
        List<(int Index, string Q, string A, int Page)> allPairs,
        string userQuery, int maxPairs)
    {
        var queryLower = userQuery.ToLowerInvariant();
        var queryWords = queryLower
            .Split([' ', '?', '!', '.', ',', ';', ':', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2)
            .ToHashSet();

        // Check if user is asking by number (e.g., "pergunta 22", "question 22", "Q22")
        var numberMatch = System.Text.RegularExpressions.Regex.Match(
            queryLower, @"(?:pergunta|question|q|número|numero|n[.º]?)\s*(\d+)");
        int? requestedNumber = numberMatch.Success ? int.Parse(numberMatch.Groups[1].Value) : null;

        var scored = allPairs.Select(pair =>
        {
            var score = 0.0;
            var qLower = pair.Q.ToLowerInvariant();
            var aLower = pair.A.ToLowerInvariant();

            // Exact number match (highest priority — user asking for Q22)
            if (requestedNumber.HasValue && pair.Index == requestedNumber.Value)
                score += 100;

            // Substring match (query text appears in Q or A, or vice versa)
            if (qLower.Contains(queryLower) || queryLower.Contains(qLower))
                score += 50;
            if (aLower.Contains(queryLower))
                score += 30;

            // Word overlap scoring
            var qWords = qLower
                .Split([' ', '?', '!', '.', ',', ';', ':', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2)
                .ToHashSet();
            var aWords = aLower
                .Split([' ', '?', '!', '.', ',', ';', ':', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2)
                .ToHashSet();

            var qOverlap = queryWords.Intersect(qWords).Count();
            var aOverlap = queryWords.Intersect(aWords).Count();
            score += qOverlap * 5; // Q match weighted higher
            score += aOverlap * 2; // A match lower weight

            return (Pair: pair, Score: score);
        })
        .OrderByDescending(x => x.Score)
        .ToList();

        // Take top N, but also include neighbors of high-scoring pairs for context
        var selectedIndices = new HashSet<int>();
        foreach (var item in scored.Take(maxPairs))
        {
            selectedIndices.Add(item.Pair.Index);
            // Include immediate neighbors for context continuity
            if (item.Score > 10)
            {
                var neighbor = allPairs.FirstOrDefault(p => p.Index == item.Pair.Index - 1);
                if (neighbor.Q != null) selectedIndices.Add(neighbor.Index);
                neighbor = allPairs.FirstOrDefault(p => p.Index == item.Pair.Index + 1);
                if (neighbor.Q != null) selectedIndices.Add(neighbor.Index);
            }
        }

        return allPairs
            .Where(p => selectedIndices.Contains(p.Index))
            .OrderBy(p => p.Index)
            .Take(maxPairs + 5) // Allow a few extra for neighbors
            .ToList();
    }
}

public record ChatResponse(
    string Answer,
    int SourceCount,
    string QueryType,
    IReadOnlyList<string>? SourceFiles = null,
    string Confidence = "Medium",
    IReadOnlyList<SourceDetail>? Sources = null);

public record SourceDetail(string FileName, string DataSource, string? Field = null);

public enum QueryType
{
    Metadata,
    Semantic,
    Hybrid
}
