using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

/// <summary>
/// Creates hierarchical document chunks using the parent-child pattern (Phase 2).
/// Different document types get specialized chunking strategies (Phase 7).
/// Parent chunks are embedded for search; children retrieved via parent for context.
/// </summary>
public static class DocumentChunkers
{
    private const int MaxChunkChars = 2000;
    private const int OverlapChars = 200;
    private const int MinChunkChars = 50;

    /// <summary>
    /// Create hierarchical chunks for a document based on its type.
    /// Returns all chunks (overview, structured data, sections, children).
    /// </summary>
    public static List<DocumentChunk> CreateChunks(ProcessedFile file)
        => CreateChunks(file, visionQAPairs: null);

    /// <summary>
    /// Create hierarchical chunks with optional pre-extracted vision Q&A pairs.
    /// When visionQAPairs are provided for FAQ-like documents, they replace
    /// the regex-based text extraction for higher accuracy on table-based PDFs.
    /// </summary>
    public static List<DocumentChunk> CreateChunks(ProcessedFile file, List<ExtractedQAPair>? visionQAPairs)
    {
        // If vision Q&A pairs were extracted, always use FAQ chunking
        if (visionQAPairs is { Count: > 0 })
            return CreateFaqChunks(file, visionQAPairs);

        return file.DocumentType switch
        {
            "Bill" => CreateBillChunks(file),
            "Invoice" or "Receipt" => CreateInvoiceChunks(file),
            "FAQ" or "Manual" or "Questionnaire" => CreateFaqChunks(file, visionQAPairs: null),
            _ when IsFaqLike(file.FullExtraction) => CreateFaqChunks(file, visionQAPairs: null),
            _ => CreateGenericChunks(file)
        };
    }

    /// <summary>
    /// Get the searchable content for embedding from a chunk (includes context prefix).
    /// </summary>
    public static string GetEmbeddingContent(DocumentChunk chunk, ProcessedFile file)
    {
        var prefix = $"File: {file.OriginalFileName} | Type: {file.DocumentType}";

        return chunk.ChunkType switch
        {
            ChunkType.StructuredData => $"{prefix}\n\n{chunk.Content}",
            ChunkType.Overview => chunk.Content, // Already has metadata
            _ => $"{prefix}\n\n{chunk.Content}"
        };
    }

    // --- Bill-specific chunking (Phase 7.1) ---

    private static List<DocumentChunk> CreateBillChunks(ProcessedFile file)
    {
        var chunks = new List<DocumentChunk>();
        var idx = 0;

        // Chunk 0: Overview (summary + metadata + key facts from structured data)
        var overviewChunk = CreateOverviewChunk(file, idx++);
        chunks.Add(overviewChunk);

        // Chunk 1: Structured Data as standalone searchable chunk
        // This is CRITICAL — gives "how much total" queries a direct match
        var structuredChunk = CreateStructuredDataChunk(file, overviewChunk.Id, idx++);
        if (structuredChunk != null) chunks.Add(structuredChunk);

        // Chunk 2+: Optimized bill text sections
        var optimizedText = OptimizeBillText(file.FullExtraction, file.StructuredDataJson);
        var sections = SplitBySections(optimizedText);

        foreach (var section in sections)
        {
            if (section.Length < MinChunkChars) continue;

            var sectionChunk = new DocumentChunk
            {
                ParentFileId = file.Id,
                ParentChunkId = overviewChunk.Id,
                ChunkIndex = idx++,
                ChunkType = ChunkType.Section,
                Content = section,
                TokenEstimate = EstimateTokens(section),
                IsEmbedded = true // Section-level chunks are embedded
            };
            chunks.Add(sectionChunk);
        }

        return chunks;
    }

    /// <summary>
    /// Restructures raw bill text into a search-optimized format (Phase 7.1).
    /// Puts key summary facts first, then cleaned detailed content.
    /// </summary>
    private static string OptimizeBillText(string rawText, string structuredJson)
    {
        var sb = new StringBuilder();

        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(structuredJson);
            if (json.ValueKind == JsonValueKind.Object)
            {
                sb.AppendLine("=== BILL SUMMARY ===");
                AppendJsonField(sb, json, "provider_name", "Provider");
                AppendJsonField(sb, json, "vendor_name", "Provider");
                AppendJsonField(sb, json, "service_type", "Service");
                AppendJsonField(sb, json, "billing_period", "Period");
                AppendJsonField(sb, json, "total_amount", "Total Amount Due");
                AppendJsonField(sb, json, "due_date", "Due Date");
                AppendJsonField(sb, json, "customer_name", "Customer");
                AppendJsonField(sb, json, "usage_amount", "Consumption");
                sb.AppendLine();

                // Charges breakdown
                if (json.TryGetProperty("current_charges", out var charges) && charges.ValueKind == JsonValueKind.Object)
                {
                    sb.AppendLine("=== CHARGES BREAKDOWN ===");
                    foreach (var charge in charges.EnumerateObject())
                        sb.AppendLine($"  {charge.Name}: {charge.Value}");
                    sb.AppendLine();
                }
            }
        }
        catch { /* fall through to raw text */ }

        sb.AppendLine("=== DETAILED CONTENT ===");
        sb.AppendLine(CleanRawText(rawText));

        return sb.ToString();
    }

    // --- Invoice-specific chunking ---

    private static List<DocumentChunk> CreateInvoiceChunks(ProcessedFile file)
    {
        // Same as bill but may have line items
        var chunks = new List<DocumentChunk>();
        var idx = 0;

        var overviewChunk = CreateOverviewChunk(file, idx++);
        chunks.Add(overviewChunk);

        var structuredChunk = CreateStructuredDataChunk(file, overviewChunk.Id, idx++);
        if (structuredChunk != null) chunks.Add(structuredChunk);

        // Content chunks with standard splitting
        var textChunks = SplitTextIntoChunks(file.FullExtraction, MaxChunkChars, OverlapChars);
        foreach (var text in textChunks)
        {
            if (text.Length < MinChunkChars) continue;
            chunks.Add(new DocumentChunk
            {
                ParentFileId = file.Id,
                ParentChunkId = overviewChunk.Id,
                ChunkIndex = idx++,
                ChunkType = ChunkType.Section,
                Content = text,
                TokenEstimate = EstimateTokens(text),
                IsEmbedded = true
            });
        }

        return chunks;
    }

    // --- FAQ-specific chunking (Phase 7.2) ---

    private static List<DocumentChunk> CreateFaqChunks(ProcessedFile file, List<ExtractedQAPair>? visionQAPairs)
    {
        var chunks = new List<DocumentChunk>();
        var idx = 0;

        // FAQ overview: lean version without full structured data (Q&A pairs are individual chunks)
        var overviewChunk = CreateFaqOverviewChunk(file, idx++);
        chunks.Add(overviewChunk);

        // For FAQ docs, skip the big structured data chunk — the Q&A pairs ARE the structured data
        // The overview chunk already has summary + metadata for broad searches

        // Priority 1: Q&A pairs from structured JSON (produced by page-level text extraction)
        var jsonQAPairs = ExtractQAPairsFromStructuredJson(file.StructuredDataJson);
        if (jsonQAPairs.Count > 0)
        {
            var pairNum = 0;
            foreach (var (q, a, page) in jsonQAPairs)
            {
                pairNum++;
                // Include Q number in content for better vector search matching
                // ("pergunta 22", "Q22" will now match against "Q22/Pergunta 22:")
                var qaContent = $"Q{pairNum}/Pergunta {pairNum} (página {page}): {q}\nA{pairNum}: {a}";
                chunks.Add(new DocumentChunk
                {
                    ParentFileId = file.Id,
                    ParentChunkId = overviewChunk.Id,
                    ChunkIndex = idx++,
                    ChunkType = ChunkType.QAPair,
                    Content = qaContent,
                    MetadataJson = JsonSerializer.Serialize(new { question = q, page, questionNumber = pairNum }),
                    TokenEstimate = EstimateTokens(qaContent),
                    IsEmbedded = true
                });
            }
            return chunks;
        }

        // Priority 2: Vision-extracted Q&A pairs (if VisionQAExtractor was used)
        if (visionQAPairs is { Count: > 0 })
        {
            var qaChunks = VisionQAExtractor.CreateQAChunks(file, visionQAPairs, overviewChunk.Id, idx);
            chunks.AddRange(qaChunks);
            return chunks;
        }

        // Priority 3: Regex-based Q&A detection from extracted text
        var regexPairs = DetectQAPairs(file.FullExtraction);
        if (regexPairs.Count > 0)
        {
            foreach (var (question, answer) in regexPairs)
            {
                var qaContent = $"Question: {question}\nAnswer: {answer}";
                chunks.Add(new DocumentChunk
                {
                    ParentFileId = file.Id,
                    ParentChunkId = overviewChunk.Id,
                    ChunkIndex = idx++,
                    ChunkType = ChunkType.QAPair,
                    Content = qaContent,
                    MetadataJson = JsonSerializer.Serialize(new { question }),
                    TokenEstimate = EstimateTokens(qaContent),
                    IsEmbedded = true
                });
            }
        }
        else
        {
            // Didn't detect Q&A patterns, fall back to generic text chunks
            var textChunks = SplitTextIntoChunks(file.FullExtraction, MaxChunkChars, OverlapChars);
            foreach (var text in textChunks)
            {
                if (text.Length < MinChunkChars) continue;
                chunks.Add(new DocumentChunk
                {
                    ParentFileId = file.Id,
                    ParentChunkId = overviewChunk.Id,
                    ChunkIndex = idx++,
                    ChunkType = ChunkType.Section,
                    Content = text,
                    TokenEstimate = EstimateTokens(text),
                    IsEmbedded = true
                });
            }
        }

        return chunks;
    }

    /// <summary>
    /// Extract Q&A pairs from the StructuredDataJson field.
    /// Looks for qa_pairs array with {q, a, page} objects.
    /// </summary>
    private static List<(string Question, string Answer, int Page)> ExtractQAPairsFromStructuredJson(string? structuredJson)
    {
        if (string.IsNullOrWhiteSpace(structuredJson) || structuredJson == "{}")
            return [];

        try
        {
            using var doc = JsonDocument.Parse(structuredJson);
            if (!doc.RootElement.TryGetProperty("qa_pairs", out var pairsArr) ||
                pairsArr.ValueKind != JsonValueKind.Array)
                return [];

            var pairs = new List<(string, string, int)>();
            foreach (var pair in pairsArr.EnumerateArray())
            {
                var q = pair.TryGetProperty("q", out var qProp) ? qProp.GetString()?.Trim() : null;
                var a = pair.TryGetProperty("a", out var aProp) ? aProp.GetString()?.Trim() : null;
                var page = pair.TryGetProperty("page", out var pProp) && pProp.TryGetInt32(out var p) ? p : 0;

                if (!string.IsNullOrWhiteSpace(q) && !string.IsNullOrWhiteSpace(a))
                    pairs.Add((q, a, page));
            }

            return pairs;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // --- Generic chunking (default) ---

    private static List<DocumentChunk> CreateGenericChunks(ProcessedFile file)
    {
        var chunks = new List<DocumentChunk>();
        var idx = 0;

        var overviewChunk = CreateOverviewChunk(file, idx++);
        chunks.Add(overviewChunk);

        var structuredChunk = CreateStructuredDataChunk(file, overviewChunk.Id, idx++);
        if (structuredChunk != null) chunks.Add(structuredChunk);

        // Standard text chunking
        var textChunks = SplitTextIntoChunks(file.FullExtraction, MaxChunkChars, OverlapChars);
        foreach (var text in textChunks)
        {
            if (text.Length < MinChunkChars) continue;
            chunks.Add(new DocumentChunk
            {
                ParentFileId = file.Id,
                ParentChunkId = overviewChunk.Id,
                ChunkIndex = idx++,
                ChunkType = ChunkType.Section,
                Content = text,
                TokenEstimate = EstimateTokens(text),
                IsEmbedded = true
            });
        }

        return chunks;
    }

    // --- Shared chunk creation helpers ---

    private static DocumentChunk CreateOverviewChunk(ProcessedFile file, int index)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"File: {file.OriginalFileName}");
        sb.AppendLine($"Type: {file.DocumentType}");
        sb.AppendLine($"Tags: {string.Join(", ", file.Tags.Select(t => t.Name))}");
        sb.AppendLine();
        sb.AppendLine($"Summary: {file.Summary}");

        // Include flattened internal search tags for better embedding
        if (!string.IsNullOrWhiteSpace(file.InternalSearchMetadataJson) && file.InternalSearchMetadataJson != "{}")
        {
            var flatTags = InternalSearchTagGenerator.FlattenForEmbedding(file.InternalSearchMetadataJson);
            if (!string.IsNullOrEmpty(flatTags))
                sb.AppendLine($"Search context: {flatTags}");
        }

        if (!string.IsNullOrEmpty(file.StructuredDataJson) && file.StructuredDataJson != "{}")
        {
            sb.AppendLine();
            sb.AppendLine("Extracted Data:");
            try
            {
                var json = JsonSerializer.Deserialize<JsonElement>(file.StructuredDataJson);
                AppendStructuredDataFlat(sb, json);
            }
            catch { /* skip */ }
        }

        var content = sb.ToString();

        // Hard cap for embedding model context limits
        if (content.Length > MaxChunkChars * 3)
            content = content[..(MaxChunkChars * 3)] + "\n[... truncated for embedding]";

        return new DocumentChunk
        {
            ParentFileId = file.Id,
            ChunkIndex = index,
            ChunkType = ChunkType.Overview,
            Content = content,
            TokenEstimate = EstimateTokens(content),
            IsEmbedded = true
        };
    }

    /// <summary>
    /// Create a lightweight overview chunk for FAQ documents.
    /// Excludes full structured data (Q&A pairs are individual chunks) to stay within embedding model limits.
    /// </summary>
    private static DocumentChunk CreateFaqOverviewChunk(ProcessedFile file, int index)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"File: {file.OriginalFileName}");
        sb.AppendLine($"Type: {file.DocumentType} (FAQ/Q&A Document)");
        sb.AppendLine($"Tags: {string.Join(", ", file.Tags.Select(t => t.Name))}");
        sb.AppendLine();
        sb.AppendLine($"Summary: {file.Summary}");

        // Include search tags for discovery
        if (!string.IsNullOrWhiteSpace(file.InternalSearchMetadataJson) && file.InternalSearchMetadataJson != "{}")
        {
            var flatTags = InternalSearchTagGenerator.FlattenForEmbedding(file.InternalSearchMetadataJson);
            if (!string.IsNullOrEmpty(flatTags))
                sb.AppendLine($"Search context: {flatTags}");
        }

        // Only include document_title and total_questions from structured data — NOT the full Q&A array
        if (!string.IsNullOrEmpty(file.StructuredDataJson) && file.StructuredDataJson != "{}")
        {
            try
            {
                var json = JsonSerializer.Deserialize<JsonElement>(file.StructuredDataJson);
                if (json.TryGetProperty("document_title", out var title))
                    sb.AppendLine($"Document title: {title.GetString()}");
                if (json.TryGetProperty("total_questions", out var total))
                    sb.AppendLine($"Total Q&A pairs: {total.GetInt32()}");
            }
            catch { /* skip */ }
        }

        var content = sb.ToString();
        return new DocumentChunk
        {
            ParentFileId = file.Id,
            ChunkIndex = index,
            ChunkType = ChunkType.Overview,
            Content = content,
            TokenEstimate = EstimateTokens(content),
            IsEmbedded = true
        };
    }

    private static DocumentChunk? CreateStructuredDataChunk(ProcessedFile file, Guid parentChunkId, int index)
    {
        if (string.IsNullOrWhiteSpace(file.StructuredDataJson) || file.StructuredDataJson == "{}")
            return null;

        // Format structured data as natural-language-ish text that embeds well
        var sb = new StringBuilder();
        sb.AppendLine($"Structured data for {file.OriginalFileName} ({file.DocumentType}):");

        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(file.StructuredDataJson);
            if (json.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in json.EnumerateObject())
                {
                    if (prop.Name.StartsWith("_")) continue; // Skip _confidence etc.

                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        sb.AppendLine($"  {FormatFieldName(prop.Name)}:");
                        foreach (var sub in prop.Value.EnumerateObject())
                            sb.AppendLine($"    {FormatFieldName(sub.Name)}: {sub.Value}");
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        sb.AppendLine($"  {FormatFieldName(prop.Name)}: [{prop.Value.GetArrayLength()} items]");
                    }
                    else
                    {
                        sb.AppendLine($"  {FormatFieldName(prop.Name)}: {prop.Value}");
                    }
                }
            }
        }
        catch { return null; }

        var content = sb.ToString();
        if (content.Length < MinChunkChars) return null;

        return new DocumentChunk
        {
            ParentFileId = file.Id,
            ParentChunkId = parentChunkId,
            ChunkIndex = index,
            ChunkType = ChunkType.StructuredData,
            Content = content,
            TokenEstimate = EstimateTokens(content),
            IsEmbedded = true
        };
    }

    // --- Text splitting helpers ---

    public static List<string> SplitTextIntoChunks(string text, int maxChunkChars, int overlapChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Length <= maxChunkChars) return [text];

        var chunks = new List<string>();
        var pos = 0;

        while (pos < text.Length)
        {
            var end = Math.Min(pos + maxChunkChars, text.Length);
            if (end < text.Length)
            {
                // Find a natural break point
                end = FindNaturalBreak(text, pos, end);
            }

            var chunk = text[pos..end].Trim();
            if (chunk.Length >= MinChunkChars)
                chunks.Add(chunk);

            pos = end - (end < text.Length ? overlapChars : 0);
            if (pos >= text.Length) break;
        }

        return chunks;
    }

    private static int FindNaturalBreak(string text, int start, int maxEnd)
    {
        var searchRange = text[start..maxEnd];

        // Priority order: page breaks, paragraph breaks, sentence ends, word boundaries
        var breakPatterns = new[] { "\n---", "\n\n", "\n", ". ", "? ", "! ", " " };

        foreach (var pattern in breakPatterns)
        {
            var lastIdx = searchRange.LastIndexOf(pattern, StringComparison.Ordinal);
            if (lastIdx > searchRange.Length / 2) // Must be in the second half to avoid tiny chunks
                return start + lastIdx + pattern.Length;
        }

        return maxEnd; // Hard cut
    }

    private static List<string> SplitBySections(string text)
    {
        // Split on section headers (===, ---, page markers)
        var sections = Regex.Split(text, @"(?=={3,}|(?<=\n)-{3,}(?=\n)|(?<=\n)Page\s+\d|(?<=\n)Página\s+\d)")
            .Where(s => s.Trim().Length >= MinChunkChars)
            .ToList();

        // If sections are too large, sub-split them
        var result = new List<string>();
        foreach (var section in sections)
        {
            if (section.Length <= MaxChunkChars)
                result.Add(section);
            else
                result.AddRange(SplitTextIntoChunks(section, MaxChunkChars, OverlapChars));
        }

        return result;
    }

    // --- FAQ detection helpers ---

    private static bool IsFaqLike(string text)
    {
        var qaPatterns = new[]
        {
            @"^\s*(?:Q|Question|Pergunta)\s*[:\.?\d]",
            @"^\s*(?:A|Answer|Resposta)\s*[:\.?\d]",
            @"^\s*\d+\.\s+[A-Z].*\?",        // Numbered questions
            @"^\s*[-•]\s+.*\?\s*$"             // Bulleted questions
        };

        var lines = text.Split('\n');
        var matchCount = lines.Count(line =>
            qaPatterns.Any(p => Regex.IsMatch(line, p, RegexOptions.Multiline | RegexOptions.IgnoreCase)));

        return matchCount >= 4; // At least 4 Q&A-like patterns
    }

    private static List<(string Question, string Answer)> DetectQAPairs(string text)
    {
        var pairs = new List<(string, string)>();
        var lines = text.Split('\n');

        // Pattern 1: Q: ... A: ... or Question: ... Answer: ...
        var questionPattern = new Regex(
            @"^\s*(?:Q|Question|Pergunta)\s*[:\.]\s*(.+?)$",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        string? currentQuestion = null;
        var currentAnswer = new StringBuilder();

        foreach (var line in lines)
        {
            var qMatch = questionPattern.Match(line);
            if (qMatch.Success)
            {
                // Save previous pair
                if (currentQuestion != null && currentAnswer.Length > 0)
                    pairs.Add((currentQuestion, currentAnswer.ToString().Trim()));

                currentQuestion = qMatch.Groups[1].Value.Trim();
                currentAnswer.Clear();
                continue;
            }

            // Check for answer start marker
            var aMatch = Regex.Match(line, @"^\s*(?:A|Answer|Resposta)\s*[:\.]\s*(.+?)$", RegexOptions.IgnoreCase);
            if (aMatch.Success && currentQuestion != null)
            {
                currentAnswer.AppendLine(aMatch.Groups[1].Value.Trim());
                continue;
            }

            // Continuation of current answer
            if (currentQuestion != null)
                currentAnswer.AppendLine(line);
        }

        // Save last pair
        if (currentQuestion != null && currentAnswer.Length > 0)
            pairs.Add((currentQuestion, currentAnswer.ToString().Trim()));

        // Pattern 2: Numbered questions ending with ?
        if (pairs.Count < 3)
        {
            pairs.Clear();
            var numbered = new Regex(@"^\s*(\d+)\.\s+(.+?\?)\s*$", RegexOptions.Multiline);
            var matches = numbered.Matches(text);

            for (int i = 0; i < matches.Count; i++)
            {
                var question = matches[i].Groups[2].Value.Trim();
                var answerStart = matches[i].Index + matches[i].Length;
                var answerEnd = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
                var answer = text[answerStart..answerEnd].Trim();
                if (answer.Length > MinChunkChars)
                    pairs.Add((question, answer));
            }
        }

        return pairs;
    }

    // --- Format helpers ---

    private static string FormatFieldName(string jsonFieldName)
    {
        // "total_amount" → "Total Amount"
        return string.Join(" ", jsonFieldName.Split('_'))
            .Replace("nif", "NIF")
            .Replace("tax id", "Tax ID");
    }

    private static void AppendJsonField(StringBuilder sb, JsonElement json, string field, string label)
    {
        if (json.TryGetProperty(field, out var val) && val.ValueKind != JsonValueKind.Null)
            sb.AppendLine($"  {label}: {val}");
    }

    private static void AppendStructuredDataFlat(StringBuilder sb, JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in json.EnumerateObject())
        {
            if (prop.Name.StartsWith("_")) continue;
            sb.AppendLine($"  {FormatFieldName(prop.Name)}: {prop.Value}");
        }
    }

    private static string CleanRawText(string text)
    {
        // Remove excessive whitespace, normalize line breaks
        text = Regex.Replace(text, @"\r\n|\r", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        text = Regex.Replace(text, @"[ \t]{2,}", " ");
        return text.Trim();
    }

    private static int EstimateTokens(string text)
        => text.Length / 4; // ~4 chars per token
}
