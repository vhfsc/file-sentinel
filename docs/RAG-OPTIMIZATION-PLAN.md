# File Sentinel — RAG System Optimization Plan

**Date:** 2026-04-16  
**Status:** Planning  
**References:** ADR-016 (Memory Architecture), ADR-017 (AI Integration), [RAG-SYSTEM.md](architecture/RAG-SYSTEM.md)

---

## Executive Summary

The File Sentinel RAG system currently has solid extraction and classification pipelines, but the **chat/retrieval quality is degraded** — particularly for structured documents like bills and invoices. The specific failure case: when a user targets a file with `@file:` and asks "how much is the bill in total?", the LLM fabricates incorrect calculations instead of reading the `total_amount: 79.53 €` directly from the structured JSON data that is already correctly extracted.

### Root Cause Analysis

**The bill total problem has multiple contributing factors:**

1. **Context pollution from chunked content** — The `FullExtraction` for a 6-page Portuguese utility bill is ~16,000 chars of dense, repetitive billing data with multiple sub-invoices (Electricity: 48.45€, Debit Note: 9.04€, Gas: 20.98€, Audiovisual: 1.06€). The LLM gets overwhelmed by raw text and loses sight of the clean JSON.

2. **Structured JSON is buried in context** — `FormatFileContext()` outputs JSON after Summary but before the massive `FullExtraction`. The LLM prioritizes the last/largest section of context (recency bias).

3. **No query-aware context prioritization** — A "how much total" question should prioritize `StructuredDataJson` over raw text. Currently, all context is formatted identically regardless of query intent.

4. **Chunk embedding dilutes document identity** — Multi-chunk embeddings for bills embed partial pages that contain individual line items, confusing vector search when it retrieves these partial chunks without the overview chunk.

5. **No re-ranking beyond RRF** — RRF merges SQL and vector results but doesn't re-rank based on actual query-document relevance. A semantically relevant document with a low SQL rank gets penalized.

6. **No query preprocessing/reformulation** — The user query goes directly to embedding as-is. Queries like "how much is the bill" are ambiguous for embedding models — they match any document mentioning amounts.

---

## Optimization Strategy — 7 Phases

### Phase 1: Fix the Immediate @file: Context Problem (Critical)
**Priority: P0 — Fixes the bill total regression**

#### 1.1 Restructure Context Formatting for Targeted Files

**Problem:** When `@file:` is used, `FormatFileContext(includeFullExtraction: true)` dumps everything in a flat format. The LLM gets confused by the raw bill text containing multiple sub-amounts.

**Solution:** Restructure `FormatFileContext()` for targeted queries to present structured data PROMINENTLY:

```csharp
private static string FormatFileContext(ProcessedFile file, bool includeFullExtraction = false, 
    QueryType queryType = QueryType.Hybrid)
{
    var sb = new StringBuilder();
    sb.AppendLine($"[DB] File: {file.OriginalFileName}");
    sb.AppendLine($"  Type: {file.DocumentType} | Tags: {string.Join(", ", file.Tags.Select(t => t.Name))}");
    
    // For calculation/amount queries — lead with structured data
    if (queryType is QueryType.Hybrid or QueryType.Metadata)
    {
        if (!string.IsNullOrEmpty(structured))
        {
            sb.AppendLine();
            sb.AppendLine("  ╔══ STRUCTURED DATA (PRIMARY SOURCE — use this for amounts, dates, entities) ══╗");
            foreach (var line in structured.Split('\n'))
                sb.AppendLine($"  ║ {line}");
            sb.AppendLine("  ╚═══════════════════════════════════════════════════════════════════════════════╝");
        }
        sb.AppendLine();
        sb.AppendLine($"  Summary: {file.Summary}");
    }
    else
    {
        sb.AppendLine($"  Summary: {file.Summary}");
        // Structured data after summary for semantic queries
        if (!string.IsNullOrEmpty(structured))
        {
            sb.AppendLine($"  Structured Data:");
            foreach (var line in structured.Split('\n'))
                sb.AppendLine($"    {line}");
        }
    }
    
    // Full extraction last, clearly marked as supplementary
    if (includeFullExtraction && !string.IsNullOrWhiteSpace(file.FullExtraction))
    {
        sb.AppendLine();
        sb.AppendLine("  ─── Raw Document Text (supplementary detail — use Structured Data above for key facts) ───");
        var extraction = file.FullExtraction;
        if (extraction.Length > 16000)
            extraction = extraction[..16000] + "\n  [... truncated]";
        sb.AppendLine($"  {extraction}");
    }
    
    return sb.ToString();
}
```

#### 1.2 Enhance System Prompt for Amount/Calculation Queries

Add explicit instruction for bill/invoice queries:

```
"PRIORITY FOR AMOUNTS: When asked about totals, amounts, costs, or prices — 
 the 'total_amount' field in Structured Data is the DEFINITIVE answer. 
 Do NOT recalculate from raw document text unless the user explicitly asks for a breakdown."
```

#### 1.3 Add a "Quick Answer" Path for @file: + Simple Questions

When the query is `@file:X + "how much"/"total"/"amount"`, extract the answer directly from `StructuredDataJson` without even needing the LLM for simple factual lookups:

```csharp
// Before LLM generation, try direct JSON answer for simple @file: questions
if (targetFiles.Count == 1 && IsSimpleFactualQuery(cleanQuery))
{
    var directAnswer = TryDirectJsonAnswer(file, cleanQuery);
    if (directAnswer != null)
    {
        // Still use LLM but with a much shorter, focused prompt
        systemPrompt += $"\n\nDIRECT DATA ANSWER: The structured data shows: {directAnswer}. " +
                        "Use this as your primary answer. Add context from the document if helpful.";
    }
}
```

**Estimated Impact:** Fixes the bill total regression. The LLM will see `total_amount: 79.53 €` prominently before 16K of raw text.

---

### Phase 2: Parent-Child Chunk Pattern
**Priority: P1 — Improves context quality for all document types**

#### 2.1 Database Schema Enhancement

Add a `DocumentChunk` entity to track parent-child relationships explicitly:

```csharp
public class DocumentChunk
{
    public Guid Id { get; set; }
    public Guid ParentFileId { get; set; }           // FK to ProcessedFile
    public Guid? ParentChunkId { get; set; }          // FK to parent chunk (null = root)
    public int ChunkIndex { get; set; }               // Order within parent
    public ChunkType ChunkType { get; set; }          // Overview, Section, Paragraph, StructuredData
    public string Content { get; set; } = "";         // The actual text
    public string? ContentHash { get; set; }          // For dedup within document
    public string MetadataJson { get; set; } = "{}";  // Search-relevant metadata tags
    public int TokenCount { get; set; }               // Pre-computed token estimate
    
    // Navigation
    public ProcessedFile ParentFile { get; set; } = null!;
    public DocumentChunk? ParentChunk { get; set; }
    public List<DocumentChunk> ChildChunks { get; set; } = [];
}

public enum ChunkType
{
    Overview,          // File-level: summary + structured data + metadata
    Section,           // Page or major section boundary
    Paragraph,         // Natural paragraph within a section
    StructuredData,    // JSON structured data as standalone searchable chunk
    TableRow,          // Individual table row (for spreadsheets)
    QAPair,            // Question + Answer pair (for FAQs)
    LineItem           // Individual line item from invoice/bill
}
```

#### 2.2 Hierarchical Chunking Strategy

Replace the current flat `ChunkText()` in `FileProcessingPipeline` with a hierarchical approach:

```
Document (ProcessedFile)
├── Chunk 0: Overview (summary + structured JSON + metadata + internal search tags)
│   ├── Type: Overview
│   └── Embedded: YES (primary search target)
│
├── Chunk 1: Structured Data (just the JSON, formatted for search)
│   ├── Type: StructuredData  
│   ├── Content: "total_amount: 79.53€, provider: EDP, service: electricity, ..."
│   └── Embedded: YES (searchable via "how much" / "total" queries)
│
├── Chunk 2: Section "Page 1 - Summary"
│   ├── Type: Section
│   ├── Embedded: YES (for semantic search)
│   ├── Chunk 2.1: Paragraph "Billing details..."
│   │   └── Embedded: NO (retrieved via parent when parent matches)
│   └── Chunk 2.2: Paragraph "Meter readings..."
│       └── Embedded: NO
│
├── Chunk 3: Section "Page 2 - Electricity charges"
│   ├── Type: Section
│   ├── Embedded: YES
│   └── Children: individual line items (not embedded separately)
│
└── Chunk N: Section "Page 6 - Payment"
    ├── Type: Section
    └── Embedded: YES
```

**Key Design Decisions:**
- **Only embed parent chunks** (Overview, StructuredData, Section-level). This reduces embedding count by ~60%.
- **When a parent chunk matches**, retrieve its children automatically for full context.
- **StructuredData is a SEPARATE searchable chunk** — this is critical for queries like "how much" where the JSON values must be found directly.
- **Embed token count** to enable precise token budgeting during context building.

#### 2.3 Document-Type-Aware Chunking

Different document types need different chunking strategies:

| Document Type | Strategy |
|--------------|----------|
| Bill/Invoice | Structured Data chunk + per-page sections + line items as children |
| FAQ | QA pairs as individual parent chunks (each Q+A is independently searchable) |
| Resume | Sections (Experience, Education, Skills) as parent chunks |
| Report | Chapters/sections as parent chunks, paragraphs as children |
| Recipe | Full recipe as single chunk (usually small enough) |
| Contract | Clauses as parent chunks, sub-clauses as children |
| Spreadsheet | Table rows grouped by logical sections |

```csharp
public interface IDocumentChunker
{
    ChunkType PrimaryChunkType { get; }
    List<DocumentChunk> ChunkDocument(ProcessedFile file, string fullText, string structuredJson);
}

// Registered per document type via DI
public class BillChunker : IDocumentChunker { ... }
public class FaqChunker : IDocumentChunker { ... }
public class GenericChunker : IDocumentChunker { ... } // fallback
```

---

### Phase 3: Internal Search Tags (Private Metadata Enrichment)
**Priority: P1 — Dramatically improves retrieval precision**

#### 3.1 Concept

Add automatically generated "internal tags" during processing that are designed SOLELY to improve search — never shown to users. These tags capture:
- Semantic categories the document belongs to
- Key entities and their relationships
- Temporal markers (month names, quarters, years)
- Amount ranges ("low-value", "high-value", "under-100", "over-1000")
- Language-normalized terms (Portuguese → English equivalents)
- Domain synonyms ("fatura" = "invoice" = "bill", "NIF" = "tax-id" = "VAT number")

#### 3.2 Implementation

Add an `InternalSearchMetadata` field to `ProcessedFile`:

```csharp
// New field on ProcessedFile
public string InternalSearchMetadataJson { get; set; } = "{}";
```

Generate during processing (after structured extraction):

```csharp
private Dictionary<string, List<string>> GenerateInternalSearchMetadata(
    ProcessedFile file, string structuredJson)
{
    var meta = new Dictionary<string, List<string>>();
    
    // 1. Temporal tags from billing_period or date fields
    // "billing_period": "2023-05-04 to 2023-06-03"
    // → ["2023", "may-2023", "june-2023", "q2-2023", "spring-2023"]
    meta["temporal"] = ExtractTemporalTags(structuredJson);
    
    // 2. Amount range tags
    // "total_amount": "79.53 €"  
    // → ["amount-50-100", "under-100", "mid-range"]
    meta["amount_range"] = ExtractAmountRangeTags(structuredJson);
    
    // 3. Entity tags (normalized)
    // "provider_name": "EDP Comercial"
    // → ["edp", "edp-comercial", "utility-provider", "electricity-provider"]
    meta["entities"] = ExtractEntityTags(structuredJson);
    
    // 4. Cross-language synonyms
    // DocumentType: "Bill" with service_type: "electricity"
    // → ["bill", "fatura", "conta", "electricity", "eletricidade", "luz", "energy", "energia"]
    meta["synonyms"] = GenerateCrossLanguageSynonyms(file.DocumentType, structuredJson);
    
    // 5. Content type markers
    // → ["has-amounts", "has-dates", "has-line-items", "multi-page", "has-meter-readings"]
    meta["content_markers"] = DetectContentMarkers(file);
    
    return meta;
}
```

#### 3.3 Use Internal Tags in Embedding

Prepend internal tags to the Overview chunk content before embedding:

```csharp
// When creating Overview chunk embedding:
var searchableContent = new StringBuilder();
searchableContent.AppendLine($"[SEARCH TAGS: {string.Join(", ", allInternalTags)}]");
searchableContent.AppendLine($"File: {file.OriginalFileName}");
searchableContent.AppendLine($"Type: {file.DocumentType}");
// ... rest of overview
```

This dramatically improves vector search because the embedding now captures semantic relationships that would otherwise be missed (e.g., a query for "electricity bills" matches a document tagged with "eletricidade", "luz", "energy").

#### 3.4 Use Internal Tags in SQL Search

Enhance `SearchAsync()` to also search `InternalSearchMetadataJson`:

```csharp
// In ProcessedFileRepository.SearchAsync():
.Where(f => f.Summary.Contains(keyword) 
    || f.StructuredDataJson.Contains(keyword)
    || f.InternalSearchMetadataJson.Contains(keyword)  // NEW
    || f.FullExtraction.Contains(keyword))
```

---

### Phase 4: Query Preprocessing & Intent Analysis
**Priority: P1 — Reduces false matches and improves retrieval query quality**

#### 4.1 Query Reformulation Pipeline

Before sending the query to search, process it through a pipeline:

```
User: "@file:20260415-222659_EDP_20230626.pdf how much is the bill in total?"
  │
  ▼
[Step 1] Directive Extraction (existing)
  → cleanQuery: "how much is the bill in total?"
  → targetFiles: ["20260415-222659_EDP_20230626.pdf"]
  │
  ▼
[Step 2] Intent Classification (NEW — LLM-based for complex, rule-based for simple)
  → intent: FactualLookup
  → dataField: "total_amount"
  → confidence: 0.95
  │
  ▼
[Step 3] Query Noise Removal (NEW)
  → Remove filler words: "how much is the bill in total" → "bill total amount"
  → Remove articles/prepositions that hurt embedding: "the", "in", "is"
  │
  ▼
[Step 4] Query Expansion (Enhanced)
  → Add synonyms: "bill total amount" → "bill total amount | fatura valor total | invoice sum"
  → Add field hints: append "total_amount" for structured search
  │
  ▼
[Step 5] Retrieval Query
  → semanticQuery: "bill total amount fatura valor total"
  → sqlQuery: "total_amount" (targeted field search)
  → directFields: ["total_amount"] (try direct JSON lookup first)
```

#### 4.2 Intent Types

```csharp
public enum QueryIntent
{
    FactualLookup,      // "how much", "what is the total", "who is the provider"
    ListItems,          // "list all invoices", "show me bills from May"
    Summarize,          // "summarize this document", "what is this about"
    Compare,            // "compare bill A and B"
    Calculate,          // "sum all bills from 2023", "average monthly cost"
    Explain,            // "explain the charges", "what does this mean"
    Search,             // "find documents about insurance"
    Conversational      // "hello", "thank you"
}
```

#### 4.3 Noise Removal for Embedding Queries

The embedding model performs WORSE with natural language queries vs. keyword-dense queries. "How much is the bill in total?" has 50% noise words. Transform before embedding:

```csharp
private static string CleanQueryForEmbedding(string query)
{
    // Remove question words and fillers that add noise to embeddings
    var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "how", "much", "is", "the", "a", "an", "in", "of", "for", "to", "and", "or",
        "what", "which", "where", "when", "who", "can", "you", "tell", "me", "about",
        "please", "thanks", "show", "give", "do", "does", "did", "will", "would",
        "could", "should", "there", "this", "that", "these", "those",
        // Portuguese equivalents
        "quanto", "qual", "como", "onde", "quando", "quem", "por", "para", "com",
        "uma", "uns", "umas", "esse", "essa", "este", "esta"
    };
    
    var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var cleaned = words.Where(w => !stopWords.Contains(w)).ToList();
    
    // Keep at least 2 words — don't over-strip
    return cleaned.Count >= 2 
        ? string.Join(" ", cleaned) 
        : query;
}
```

---

### Phase 5: Re-Ranking with Cross-Encoder or LLM
**Priority: P2 — Improves precision for multi-document queries**

#### 5.1 Two-Stage Retrieval

```
Stage 1: Broad Retrieval (existing)
  → SQL search: top 20 results
  → Vector search: top 30 results
  → RRF merge: top 20 candidates
  │
  ▼
Stage 2: Re-Ranking (NEW)
  → Score each candidate against the actual query
  → Use one of:
    a) LLM-based scoring (slow but accurate)
    b) Cross-encoder model (fast, requires model)
    c) Heuristic scoring (fastest, good enough)
  → Return top 5-10 re-ranked results
```

#### 5.2 Heuristic Re-Ranker (Phase 5a — No Extra Model Required)

Before investing in a cross-encoder, implement heuristic re-ranking:

```csharp
public class HeuristicReRanker
{
    public List<RankedDocument> ReRank(string query, List<RetrievedDocument> candidates)
    {
        var queryTerms = ExtractKeyTerms(query);
        var queryIntent = ClassifyIntent(query);
        
        return candidates.Select(doc =>
        {
            double score = doc.RelevanceScore; // Start with RRF score
            
            // Boost 1: Exact term matches in structured data (×1.5)
            var structuredMatches = CountTermMatches(queryTerms, doc.StructuredData);
            score += structuredMatches * 0.15;
            
            // Boost 2: Document type match (×1.3)
            if (queryIntent.ExpectedDocType == doc.DocumentType)
                score *= 1.3;
            
            // Boost 3: Recency boost for time-sensitive queries
            if (queryIntent.IsTimeSensitive && doc.ProcessedAt.HasValue)
                score += RecencyBoost(doc.ProcessedAt.Value);
            
            // Boost 4: Tag match (×1.2)
            if (queryTerms.Any(t => doc.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)))
                score *= 1.2;
            
            // Penalty: Low confidence classifications
            if (doc.ClassificationConfidence < 0.7)
                score *= 0.8;
            
            return new RankedDocument(doc, score);
        })
        .OrderByDescending(r => r.Score)
        .ToList();
    }
}
```

#### 5.3 LLM-Based Re-Ranker (Phase 5b — More Accurate, Higher Latency)

For complex queries where heuristic re-ranking isn't sufficient:

```csharp
public async Task<List<RankedDocument>> ReRankWithLlm(
    string query, List<RetrievedDocument> candidates, CancellationToken ct)
{
    // Only re-rank top 5 candidates to minimize LLM calls
    var topCandidates = candidates.Take(5).ToList();
    
    var prompt = $"""
        Rate each document's relevance to the query on a scale of 0-10.
        Query: "{query}"
        
        Documents:
        {string.Join("\n", topCandidates.Select((c, i) => 
            $"{i+1}. [{c.DocumentType}] {c.FileName}: {c.Summary}"))}
        
        Return JSON array: [{{\"index\": 1, \"score\": 8, \"reason\": \"...\"}}]
        """;
    
    var result = await _llm.GenerateJsonAsync<List<ReRankScore>>(
        "You are a document relevance scorer.", prompt, 0.1f, ct);
    
    // Merge LLM scores with original RRF scores
    // ...
}
```

---

### Phase 6: Hybrid Search Optimization (Vector + SQL Synergy)
**Priority: P2 — Improves recall for structured queries**

#### 6.1 SQL Search Enhancement — Field-Aware Search

Current SQL search is keyword-based across all fields. Enhance to be field-aware:

```csharp
public async Task<List<ProcessedFile>> SearchAsync(string query, QueryIntent intent, CancellationToken ct)
{
    var dbQuery = _context.ProcessedFiles.Include(f => f.Tags)
        .Where(f => f.Status == ProcessingStatus.Completed);
    
    switch (intent)
    {
        case QueryIntent.FactualLookup:
            // Search primarily in StructuredDataJson for specific values
            dbQuery = dbQuery.Where(f => f.StructuredDataJson.Contains(query));
            break;
            
        case QueryIntent.ListItems:
            // Search by document type and tags
            dbQuery = dbQuery.Where(f => 
                f.DocumentType.Contains(query) || 
                f.Tags.Any(t => t.Name.Contains(query)));
            break;
            
        case QueryIntent.Search:
            // Full-text search across all fields (current behavior)
            dbQuery = dbQuery.Where(f => 
                f.Summary.Contains(query) || f.FullExtraction.Contains(query) || 
                f.StructuredDataJson.Contains(query));
            break;
    }
    
    return await dbQuery.OrderByDescending(f => f.ProcessedAt).Take(20).ToListAsync(ct);
}
```

#### 6.2 Structured Data SQL Queries

For amount-based queries, extract the numerical value from `StructuredDataJson` and enable range queries:

```csharp
// Add denormalized amount field to ProcessedFile for fast SQL queries
public decimal? ExtractedTotalAmount { get; set; }  // Parsed from structured JSON during processing

// Then queries like "bills over 50€" become:
dbQuery = dbQuery.Where(f => f.ExtractedTotalAmount >= 50);
```

#### 6.3 Adaptive Weight Tuning

Instead of fixed SQL=0.4/Vector=0.6 weights, adapt based on query type:

| Query Type | SQL Weight | Vector Weight | Rationale |
|-----------|-----------|--------------|-----------|
| FactualLookup | 0.7 | 0.3 | Facts live in structured data (SQL) |
| Summarize | 0.2 | 0.8 | Semantic understanding needed |
| ListItems | 0.8 | 0.2 | Metadata/tag search is SQL-native |
| Search | 0.4 | 0.6 | Balanced (current default) |
| Calculate | 0.6 | 0.4 | Needs precise numerical data |
| Compare | 0.3 | 0.7 | Semantic similarity for comparison |

```csharp
private (double SqlWeight, double VectorWeight) GetAdaptiveWeights(QueryIntent intent)
{
    return intent switch
    {
        QueryIntent.FactualLookup => (0.7, 0.3),
        QueryIntent.Summarize or QueryIntent.Explain => (0.2, 0.8),
        QueryIntent.ListItems => (0.8, 0.2),
        QueryIntent.Calculate => (0.6, 0.4),
        QueryIntent.Compare => (0.3, 0.7),
        _ => (_options.SqlWeight, _options.VectorWeight)
    };
}
```

---

### Phase 7: Document Structure Optimization at Ingestion
**Priority: P2 — Improves quality for specific document types**

#### 7.1 Pre-Processing for Bills/Invoices

Bills like the EDP example have a known structure. During extraction, restructure the raw text:

```csharp
public class BillStructureOptimizer
{
    /// <summary>
    /// Restructures raw bill text into a search-optimized format.
    /// Instead of raw OCR text with page breaks and formatting artifacts,
    /// produces clean, hierarchical text that embeds well.
    /// </summary>
    public string OptimizeBillText(string rawText, JsonElement structuredData)
    {
        var sb = new StringBuilder();
        
        // 1. Clear header with all key facts
        sb.AppendLine("=== BILL SUMMARY ===");
        sb.AppendLine($"Provider: {GetField(structuredData, "provider_name")}");
        sb.AppendLine($"Service: {GetField(structuredData, "service_type")}");
        sb.AppendLine($"Period: {GetField(structuredData, "billing_period")}");
        sb.AppendLine($"Total Amount Due: {GetField(structuredData, "total_amount")}");
        sb.AppendLine($"Due Date: {GetField(structuredData, "due_date")}");
        sb.AppendLine();
        
        // 2. Charges breakdown (from structured data if available)
        if (structuredData.TryGetProperty("current_charges", out var charges))
        {
            sb.AppendLine("=== CHARGES BREAKDOWN ===");
            foreach (var charge in charges.EnumerateObject())
                sb.AppendLine($"  {charge.Name}: {charge.Value}");
            sb.AppendLine();
        }
        
        // 3. Clean raw text (remove encoding artifacts, normalize whitespace)
        sb.AppendLine("=== DETAILED CONTENT ===");
        sb.AppendLine(CleanBillText(rawText));
        
        return sb.ToString();
    }
}
```

#### 7.2 FAQ Document Restructuring

FAQ documents should be chunked as Q&A pairs, not arbitrary text blocks:

```csharp
public class FaqChunker : IDocumentChunker
{
    public List<DocumentChunk> ChunkDocument(ProcessedFile file, string fullText, string structuredJson)
    {
        var chunks = new List<DocumentChunk>();
        
        // Detect Q&A patterns: "Q:", "Question:", "Pergunta:", numbered lists, bold headers
        var qaPairs = DetectQAPairs(fullText);
        
        foreach (var (question, answer, index) in qaPairs)
        {
            chunks.Add(new DocumentChunk
            {
                ParentFileId = file.Id,
                ChunkIndex = index,
                ChunkType = ChunkType.QAPair,
                Content = $"Question: {question}\nAnswer: {answer}",
                MetadataJson = JsonSerializer.Serialize(new { question, answerPreview = answer[..Math.Min(200, answer.Length)] })
            });
        }
        
        return chunks;
    }
}
```

#### 7.3 Embedding Model Optimization

**Current:** `nomic-embed-text` (768 dimensions)  
**Consideration:** The embedding model may not be optimal. Evaluate:

| Model | Dims | Strengths | Weaknesses |
|-------|------|-----------|------------|
| nomic-embed-text | 768 | Good general purpose, fast | Weaker on multilingual |
| mxbai-embed-large | 1024 | Better quality, multilingual | Slower, larger vectors |
| bge-m3 | 1024 | Excellent multilingual, ColBERT support | Heavier |
| snowflake-arctic-embed | 768 | Strong retrieval benchmarks | English-focused |

**Recommendation:** Given the Portuguese+English bilingual corpus, evaluate `bge-m3` or `mxbai-embed-large` for better multilingual embedding quality. This is a config change + re-embed operation.

---

## Implementation Priority & Dependencies

```
Phase 1: Fix @file: context (P0)
  ├── 1.1 Restructure FormatFileContext           → RagQueryHandler.cs
  ├── 1.2 Enhance system prompt for amounts        → RagQueryHandler.cs
  └── 1.3 Direct JSON answer path                  → RagQueryHandler.cs
  
Phase 2: Parent-Child chunks (P1)
  ├── 2.1 DocumentChunk entity + migration         → Domain, Infrastructure
  ├── 2.2 Hierarchical chunking                    → FileProcessingPipeline.cs
  └── 2.3 Document-type-aware chunkers             → New IDocumentChunker implementations
  Depends on: Phase 1 (context formatting)

Phase 3: Internal search tags (P1)
  ├── 3.1 InternalSearchMetadata generation        → FileProcessingPipeline.cs
  ├── 3.2 Embed tags in overview chunk              → FileProcessingPipeline.cs
  └── 3.3 SQL search on internal tags               → ProcessedFileRepository.cs
  Independent of Phase 2

Phase 4: Query preprocessing (P1)
  ├── 4.1 Query reformulation pipeline             → New QueryPreprocessor class
  ├── 4.2 Intent classification                    → New QueryIntentClassifier class
  └── 4.3 Noise removal for embeddings             → RagQueryHandler.cs
  Independent of Phases 2-3

Phase 5: Re-ranking (P2)
  ├── 5.1 Two-stage retrieval architecture         → RagQueryHandler.cs
  ├── 5.2 Heuristic re-ranker                      → New HeuristicReRanker class
  └── 5.3 LLM-based re-ranker (optional)           → New LlmReRanker class
  Depends on: Phase 4 (intent classification)

Phase 6: Hybrid search optimization (P2)
  ├── 6.1 Field-aware SQL search                   → ProcessedFileRepository.cs
  ├── 6.2 Denormalized amount field                → ProcessedFile entity, migration
  └── 6.3 Adaptive weight tuning                   → RagQueryHandler.cs
  Depends on: Phase 4 (intent classification)

Phase 7: Document structure optimization (P2)
  ├── 7.1 Bill structure optimizer                  → New BillStructureOptimizer class
  ├── 7.2 FAQ chunker                              → New FaqChunker class
  └── 7.3 Embedding model evaluation               → Configuration, re-embed script
  Depends on: Phase 2 (parent-child chunks)
```

---

## Files to Create/Modify

### New Files
| File | Purpose |
|------|---------|
| `FileSentinel.Application/Rag/QueryPreprocessor.cs` | Query reformulation & noise removal |
| `FileSentinel.Application/Rag/QueryIntentClassifier.cs` | Intent classification (rule-based + LLM fallback) |
| `FileSentinel.Application/Rag/IDocumentChunker.cs` | Interface for document-type-aware chunking |
| `FileSentinel.Infrastructure/Rag/HeuristicReRanker.cs` | Heuristic re-ranking after RRF |
| `FileSentinel.Infrastructure/Rag/DocumentStructureOptimizer.cs` | Bill/FAQ/Resume text restructuring |
| `FileSentinel.Infrastructure/Rag/BillChunker.cs` | Bill-specific chunking |
| `FileSentinel.Infrastructure/Rag/FaqChunker.cs` | FAQ-specific chunking |
| `FileSentinel.Infrastructure/Rag/GenericChunker.cs` | Default chunking (current behavior) |
| `FileSentinel.Domain/DocumentChunk.cs` | Parent-Child chunk entity |
| `FileSentinel.Tests/RagSearchTests.cs` | RAG search integration tests (see test plan) |
| `docs/RAG-TEST-SCENARIOS.md` | Test scenario documentation |

### Modified Files
| File | Changes |
|------|---------|
| `RagQueryHandler.cs` | Context formatting, query preprocessing, adaptive weights, re-ranking integration |
| `FileProcessingPipeline.cs` | Internal search tags generation, hierarchical chunking, structure optimization |
| `ProcessedFileRepository.cs` | Field-aware search, internal metadata search |
| `ApplicationDbContext.cs` | DocumentChunk entity configuration, new indexes |
| `Entities.cs` | InternalSearchMetadataJson field, ExtractedTotalAmount field |
| `ProcessedFile migration` | New columns |
| `Interfaces.cs` | IDocumentChunker interface, updated IVectorStore |
| `Options.cs` | New configuration options for phases |

---

## Configuration Additions

```json
{
  "Rag": {
    // Existing...
    
    // Phase 4: Query Preprocessing
    "EnableQueryPreprocessing": true,
    "EnableQueryNoiseRemoval": true,
    "EnableQueryExpansion": true,
    
    // Phase 5: Re-Ranking  
    "EnableReRanking": true,
    "ReRankStrategy": "Heuristic",  // "Heuristic" | "Llm" | "None"
    "ReRankTopN": 5,
    
    // Phase 6: Adaptive Weights
    "EnableAdaptiveWeights": true,
    
    // Phase 3: Internal Tags
    "EnableInternalSearchTags": true,
    "EnableCrossLanguageSynonyms": true
  }
}
```

---

## Success Metrics

| Metric | Current | Target | How to Measure |
|--------|---------|--------|----------------|
| @file: "how much total" accuracy | ~20% (fabricates) | >95% | Test scenario suite |
| Bill total extraction correctness | Fails (returns 44.04 instead of 79.53) | Always correct | Automated test |
| Average retrieval precision@5 | ~60% (estimated) | >85% | Test scenarios with ground truth |
| Cross-language retrieval | Poor (PT→EN miss) | >80% recall | Bilingual test queries |
| FAQ answer accuracy | ~50% (wrong chunks) | >90% | FAQ test scenarios |
| Response latency (p50) | ~3s | <4s (with re-ranking) | Benchmarks |

---

## Risk Mitigation

1. **Re-embedding existing documents** — Phases 2, 3, and 7 require re-processing existing documents. Provide a `reprocess-all` CLI command.
2. **LLM latency from re-ranking** — Phase 5 LLM re-ranking adds ~1-2s. Use heuristic first; LLM as opt-in.
3. **Schema migration** — Phase 2 adds a new table. Use EF Core migrations; backward compatible.
4. **Embedding model change** — Phase 7.3 requires re-embedding all documents. Make embedding dimensions configurable.
5. **Feature flags** — All new features behind configuration flags for gradual rollout.

---

## Appendix: The EDP Bill Problem — Detailed Diagnosis

**Query:** `@file:20260415-222659_EDP_20230626.pdf how much is the bill in total?`

**What should happen:**
1. `@file:` directive triggers `FindByFileNameAsync("20260415-222659_EDP_20230626.pdf")`
2. File found → `FormatFileContext(file, includeFullExtraction: true)` 
3. Structured JSON includes `"total_amount": "79.53 €"`
4. LLM reads JSON and answers: **79.53 €**

**What actually happens:**
1. Steps 1-3 work correctly — the file IS found and context IS built
2. The context includes:
   - Summary (short, correct)
   - Structured JSON with `total_amount: 79.53 €` (correct)
   - Full extraction: ~16,000 chars of raw Portuguese bill text
3. The LLM gets overwhelmed by the raw text, which contains multiple sub-bills:
   - Electricity invoice: 48.45€
   - Debit note: 9.04€  
   - Gas invoice: 20.98€
   - Audiovisual: 1.06€
4. Instead of using the JSON `total_amount`, the LLM tries to manually add up sub-amounts from the raw text, gets confused, and returns **44.04 €** (wrong)

**Root cause:** The raw text dominates the context window. The LLM's attention mechanism gives more weight to the longer, more detailed raw text than the concise JSON summary.

**Fix (Phase 1):**
- Put structured JSON FIRST with clear visual markers
- Add explicit instruction: "total_amount in JSON IS the answer"
- Cap raw text at 8000 chars for targeted single-file queries (less text = less confusion)
- For simple factual queries, consider skipping raw text entirely
