# File Sentinel — Master Project Plan

**Date:** 2026-04-12  
**Status:** First Draft  

---

## 1. Executive Summary

File Sentinel is a local-first, AI-powered file organization system that:

1. **Watches** a source folder for new files (PDF, images, DOCX, TXT, etc.)
2. **Identifies** file type and loads the appropriate processing skill
3. **Extracts** structured information using vision and text LLMs
4. **Classifies** documents with tags (invoices, recipes, whitepapers, personal photos, etc.)
5. **Stores** summaries + full extractions in SQL + vector databases
6. **Enables** conversational RAG queries ("How much did I pay in bills this month?")
7. **Learns** from user corrections to improve future processing

The system is **completely LLM-agnostic** — users can configure OpenAI-compatible APIs, Ollama, or embedded LlamaSharp (with automatic model download). A first-time wizard guides non-technical users through setup.

---

## 2. Phased Delivery

### Phase 1 — Foundation (MVP)
> Console app with wizard, single-file processing, basic RAG

| Feature | Priority | Details |
|---------|----------|---------|
| LLM Abstraction Layer | P0 | Microsoft.Extensions.AI with OpenAI/Ollama/LlamaSharp providers |
| Configuration Wizard (TUI) | P0 | Terminal.Gui wizard: LLM provider, model selection, folders |
| File Type Detection | P0 | MIME type + extension + magic bytes identification |
| PDF Processing Skill | P0 | Extract text, tables, metadata from PDFs |
| Image Processing Skill | P0 | Vision LLM for receipt/invoice/photo classification |
| Text Processing Skill | P0 | Plain text files (recipes, notes, logs) |
| SQLite Storage | P0 | Processed files, tags, extractions, metadata |
| Vector Storage | P0 | Embeddings for semantic search (SQLite with vector extensions) |
| Basic RAG Chat | P0 | Query processed files via conversational interface |
| Structured Logging | P0 | Serilog with correlation IDs per file processing |

### Phase 2 — Intelligence
> Wolverine saga pipeline, multi-model support, learning system

| Feature | Priority | Details |
|---------|----------|---------|
| Wolverine Saga Pipeline | P1 | Full saga: Detect → Route → Extract → Classify → Store |
| DOCX Processing Skill | P1 | Word document extraction with structure preservation |
| Multi-Model Support | P1 | Vision model + text model split (e.g., qwen3-vl:2b + qwen3:4b) |
| Tag Management | P1 | User-defined expected tags, LLM suggestion for unknown types |
| Correction & Learning | P1 | User fixes trigger skill version updates (v1 → v2) |
| File Movement & Organization | P1 | Move processed files to destination folders by tag |
| Batch Processing | P1 | Process multiple files with queue management |

### Phase 3 — Service & Polish
> Background service, advanced TUI, shortcodes

| Feature | Priority | Details |
|---------|----------|---------|
| Background Service Mode | P2 | Windows Service / Linux systemd daemon |
| System Load Awareness | P2 | Pause processing during high CPU/GPU activity |
| Force Processing (Console) | P2 | User can force-trigger processing from console |
| Advanced TUI Dashboard | P2 | Processing status, file browser, tag explorer, chat |
| Chat Shortcodes | P2 | `#invoices`, `#recipes`, `@thismonth` quick filters |
| CSV/Excel Processing Skill | P2 | Spreadsheet data extraction |
| Email (.eml) Processing Skill | P2 | Email thread analysis and extraction |

### Phase 4 — Advanced RAG & Analytics
> Deep analysis, cross-document queries, analytics

| Feature | Priority | Details |
|---------|----------|---------|
| Cross-Document Analysis | P3 | "Compare all invoices from vendor X" |
| Spending Analytics | P3 | Aggregation queries over invoice/receipt data |
| Image Cataloging (Advanced) | P3 | Person detection, scene classification, clothing attributes |
| Whitepaper Summarization | P3 | Multi-section summaries with key findings |
| Export & Reporting | P3 | JSON/CSV export of processed data |
| GUI Frontend (Future) | P3 | Cross-platform desktop GUI (Avalonia or MAUI desktop) |

---

## 3. Technology Stack

| Component | Technology | Rationale |
|-----------|-----------|-----------|
| **Runtime** | .NET 10 | Latest LTS, cross-platform, unified ecosystem |
| **LLM Abstraction** | Microsoft.Extensions.AI | Vendor-agnostic `IChatClient`/`IEmbeddingGenerator` |
| **LLM Provider: Cloud** | OpenAI-compatible API | Works with OpenAI, Azure OpenAI, any compatible endpoint |
| **LLM Provider: Local** | Ollama via OllamaSharp | Mature local inference server, hot model swapping |
| **LLM Provider: Embedded** | LlamaSharp | No external dependencies, model download built-in |
| **Console UI** | Terminal.Gui (v2) | Cross-platform TUI, mouse support, theming, complex layouts |
| **CQRS/Messaging** | Wolverine | Sagas, message routing, handler pipeline |
| **Validation** | FluentValidation | Two-tier validation per ADR-003 |
| **Result Pattern** | FluentResults | `Result<T>` everywhere per ADR-002 |
| **SQL Database** | SQLite (Microsoft.Data.Sqlite) | Zero-config, cross-platform, embedded |
| **Vector Database** | SQLite + sqlite-vec | Embedded vector search, no external service |
| **ORM** | EF Core (SQLite provider) | Migrations, typed queries, familiar API |
| **PDF Reading** | PdfPig | Pure .NET, no native dependencies |
| **Image Processing** | SkiaSharp | Cross-platform image loading and resizing |
| **DOCX Reading** | DocumentFormat.OpenXml | Microsoft's official SDK |
| **Logging** | Serilog | Structured logging per ADR-007 |
| **Configuration** | IOptions\<T\> + DataAnnotations | Validated config per ADR-023 |
| **Testing** | xUnit + NSubstitute + FluentAssertions | Per ADR-018 |
| **Background Service** | Microsoft.Extensions.Hosting | `BackgroundService` / `IHostedService` |

---

## 4. Solution Structure

```
src/
├── FileSentinel.sln
│
├── FileSentinel.Domain/                    # Entities, enums, value objects (zero deps)
│   ├── Entities/
│   │   ├── ProcessedFile.cs
│   │   ├── FileTag.cs
│   │   ├── ExtractionResult.cs
│   │   └── ProcessingJob.cs
│   ├── Enums/
│   │   ├── FileCategory.cs               # PDF, Image, Document, Text, Spreadsheet, Email
│   │   ├── DocumentType.cs               # Invoice, Receipt, Whitepaper, Recipe, Photo, etc.
│   │   ├── ProcessingStatus.cs           # Pending, Detecting, Extracting, Classifying, Storing, Completed, Failed
│   │   └── LlmProvider.cs               # OpenAI, Ollama, LlamaSharp
│   └── ValueObjects/
│       ├── FileIdentity.cs               # Hash, path, MIME type, size
│       └── ExtractionMetadata.cs         # Confidence, model used, processing time
│
├── FileSentinel.Application/              # Business logic (vertical slices)
│   ├── Features/
│   │   ├── FileProcessing/
│   │   │   ├── Commands/
│   │   │   │   ├── ProcessFileCommand.cs
│   │   │   │   └── ProcessFileHandler.cs
│   │   │   ├── Queries/
│   │   │   │   ├── GetProcessedFilesQuery.cs
│   │   │   │   └── GetProcessedFilesHandler.cs
│   │   │   ├── Saga/
│   │   │   │   ├── FileProcessingSaga.cs
│   │   │   │   └── FileProcessingState.cs
│   │   │   ├── Events/
│   │   │   │   ├── FileDetectedEvent.cs
│   │   │   │   ├── FileTypeIdentifiedEvent.cs
│   │   │   │   ├── ExtractionCompletedEvent.cs
│   │   │   │   ├── ClassificationCompletedEvent.cs
│   │   │   │   └── FileProcessingFailedEvent.cs
│   │   │   ├── Compensation/
│   │   │   │   ├── RollbackExtractionCommand.cs
│   │   │   │   └── MarkFileFailedCommand.cs
│   │   │   └── DTOs/
│   │   │       ├── ProcessedFileDto.cs
│   │   │       └── ExtractionResultDto.cs
│   │   │
│   │   ├── FileDetection/
│   │   │   ├── Commands/
│   │   │   │   ├── DetectFileTypeCommand.cs
│   │   │   │   └── DetectFileTypeHandler.cs
│   │   │   └── Services/
│   │   │       ├── IFileTypeDetector.cs
│   │   │       └── FileTypeDetector.cs
│   │   │
│   │   ├── Extraction/
│   │   │   ├── Commands/
│   │   │   │   ├── ExtractFileContentCommand.cs
│   │   │   │   └── ExtractFileContentHandler.cs
│   │   │   └── Services/
│   │   │       ├── IPdfExtractor.cs
│   │   │       ├── PdfExtractor.cs
│   │   │       ├── IImageExtractor.cs
│   │   │       ├── ImageExtractor.cs
│   │   │       ├── IDocxExtractor.cs
│   │   │       ├── DocxExtractor.cs
│   │   │       ├── ITextExtractor.cs
│   │   │       └── TextExtractor.cs
│   │   │
│   │   ├── Classification/
│   │   │   ├── Commands/
│   │   │   │   ├── ClassifyDocumentCommand.cs
│   │   │   │   └── ClassifyDocumentHandler.cs
│   │   │   └── Services/
│   │   │       ├── IDocumentClassifier.cs
│   │   │       └── LlmDocumentClassifier.cs
│   │   │
│   │   ├── Storage/
│   │   │   ├── Commands/
│   │   │   │   ├── StoreProcessedFileCommand.cs
│   │   │   │   └── StoreProcessedFileHandler.cs
│   │   │   └── Services/
│   │   │       ├── IVectorStore.cs
│   │   │       └── SqliteVectorStore.cs
│   │   │
│   │   ├── Rag/
│   │   │   ├── Queries/
│   │   │   │   ├── RagQueryCommand.cs
│   │   │   │   └── RagQueryHandler.cs
│   │   │   └── Services/
│   │   │       ├── IRagService.cs
│   │   │       ├── RagService.cs
│   │   │       ├── IRetrievalService.cs
│   │   │       └── HybridRetrievalService.cs    # SQL + Vector fusion
│   │   │
│   │   ├── Tags/
│   │   │   ├── Commands/
│   │   │   │   ├── UpdateTagCommand.cs
│   │   │   │   └── UpdateTagHandler.cs
│   │   │   └── Queries/
│   │   │       ├── GetTagsQuery.cs
│   │   │       └── GetTagsHandler.cs
│   │   │
│   │   └── Corrections/
│   │       ├── Commands/
│   │       │   ├── CorrectExtractionCommand.cs
│   │       │   └── CorrectExtractionHandler.cs
│   │       └── Services/
│   │           ├── ILearningService.cs
│   │           └── SkillVersioningService.cs
│   │
│   ├── Common/
│   │   ├── Interfaces/
│   │   │   ├── IApplicationDbContext.cs
│   │   │   ├── ILlmService.cs              # Abstraction over all LLM providers
│   │   │   ├── IEmbeddingService.cs
│   │   │   └── IGpuGate.cs
│   │   └── Options/
│   │       ├── LlmOptions.cs               # Provider, model, URL, credentials
│   │       ├── ProcessingOptions.cs
│   │       ├── StorageOptions.cs
│   │       ├── WatcherOptions.cs
│   │       └── RagOptions.cs
│   │
│   └── Skills/                             # SKILL.md files per ADR-015
│       ├── pdf-invoice-processor/
│       │   └── SKILL.md
│       ├── pdf-whitepaper-processor/
│       │   └── SKILL.md
│       ├── image-receipt-processor/
│       │   └── SKILL.md
│       ├── image-cataloger/
│       │   └── SKILL.md
│       ├── text-recipe-processor/
│       │   └── SKILL.md
│       ├── text-general-processor/
│       │   └── SKILL.md
│       ├── docx-processor/
│       │   └── SKILL.md
│       └── document-classifier/
│           └── SKILL.md
│
├── FileSentinel.Infrastructure/            # EF Core, LLM clients, file I/O
│   ├── Data/
│   │   ├── ApplicationDbContext.cs
│   │   ├── Migrations/
│   │   └── Configurations/
│   │       ├── ProcessedFileConfiguration.cs
│   │       └── FileTagConfiguration.cs
│   ├── LlmProviders/
│   │   ├── OllamaLlmProvider.cs
│   │   ├── OpenAiLlmProvider.cs
│   │   ├── LlamaSharpLlmProvider.cs
│   │   ├── LlmProviderFactory.cs
│   │   └── ModelDownloadService.cs          # LlamaSharp model management
│   ├── Services/
│   │   ├── GpuGate.cs
│   │   ├── FileWatcherService.cs
│   │   ├── FileHashService.cs
│   │   └── SystemLoadMonitor.cs
│   └── VectorStorage/
│       └── SqliteVecStore.cs
│
├── FileSentinel.Console/                    # Terminal.Gui application
│   ├── Program.cs
│   ├── appsettings.json
│   ├── Views/
│   │   ├── MainWindow.cs                   # Root layout with tabs/panels
│   │   ├── WizardView.cs                   # First-time setup wizard
│   │   ├── DashboardView.cs                # Processing status, queue, stats
│   │   ├── ChatView.cs                     # RAG chat interface
│   │   ├── FileBrowserView.cs              # Browse processed files
│   │   ├── TagExplorerView.cs              # Browse by tags
│   │   ├── FileDetailView.cs              # View extraction, summary, fix
│   │   └── SettingsView.cs                 # Reconfigure LLM, folders, etc.
│   └── Services/
│       └── ConsoleOrchestrator.cs          # Coordinates TUI events with backend
│
├── FileSentinel.Worker/                     # Background service (optional)
│   ├── Program.cs
│   ├── FileProcessingWorker.cs
│   └── appsettings.json
│
└── FileSentinel.Tests/
    ├── Unit/
    │   ├── FileDetection/
    │   ├── Extraction/
    │   ├── Classification/
    │   └── Rag/
    └── Integration/
        ├── LlmProviderTests/
        └── StorageTests/
```

---

## 5. Core Workflows

### 5.1 First-Time Setup (Wizard)

```
┌─────────────────────────────────────────────────┐
│              FILE SENTINEL SETUP                 │
│                                                  │
│  Step 1: LLM Provider                           │
│  ┌─────────────────────────────────────────┐    │
│  │ ( ) OpenAI Compatible API               │    │
│  │     → URL, API Key, Model Name          │    │
│  │ ( ) Ollama (Local)                      │    │
│  │     → URL (default localhost:11434)      │    │
│  │     → Select/Pull Model                 │    │
│  │ (●) LlamaSharp (Embedded)              │    │
│  │     → Download Model from list          │    │
│  │     → GPU layers configuration          │    │
│  └─────────────────────────────────────────┘    │
│                                                  │
│  Step 2: Model Configuration                     │
│  ┌─────────────────────────────────────────┐    │
│  │ Use separate models?  [Yes] [No]        │    │
│  │                                         │    │
│  │ Vision Model: qwen3-vl:2b-instruct     │    │
│  │ Text Model:   qwen3:4b-instruct        │    │
│  │ Embed Model:  nomic-embed-text          │    │
│  │                                         │    │
│  │ OR Single model for all:               │    │
│  │ Model: qwen3-vl:4b-instruct            │    │
│  └─────────────────────────────────────────┘    │
│                                                  │
│  Step 3: Folders                                 │
│  ┌─────────────────────────────────────────┐    │
│  │ Source (watch): [/home/user/inbox    ]   │    │
│  │ Processed:      [/home/user/processed]   │    │
│  │ Failed:         [/home/user/failed   ]   │    │
│  └─────────────────────────────────────────┘    │
│                                                  │
│  Step 4: Document Types (Optional)               │
│  ┌─────────────────────────────────────────┐    │
│  │ [x] Invoices    [x] Receipts            │    │
│  │ [x] Recipes     [x] Whitepapers         │    │
│  │ [x] Photos      [ ] Custom: ________    │    │
│  │                                         │    │
│  │ Unknown files: (●) Suggest  ( ) Skip    │    │
│  └─────────────────────────────────────────┘    │
│                                                  │
│  [< Back]                      [Save & Start >]  │
└─────────────────────────────────────────────────┘
```

### 5.2 File Processing Flow (Wolverine Saga)

```
File Drops into Watched Folder
        │
        ▼
┌──────────────────┐
│  FileDetected    │ FileSystemWatcher event
│  Event           │ Debounce: wait for file write to complete
└────────┬─────────┘
         │
         ▼
┌──────────────────┐
│  DetectFileType  │ MIME type + extension + magic bytes
│  Command         │ Outputs: FileCategory (PDF/Image/Text/DOCX/...)
└────────┬─────────┘
         │
         ▼
┌──────────────────┐
│  Route to Skill  │ Based on FileCategory + initial content peek
│  (Saga Decision) │ Selects: pdf-invoice, image-receipt, text-recipe, etc.
└────────┬─────────┘
         │                              ┌────────────────────────┐
         ├── PDF ──────────────────────►│ PdfExtractor           │
         │                              │ Uses: PdfPig           │
         │                              │ Outputs: raw text,     │
         │                              │  tables, page count    │
         │                              └────────────┬───────────┘
         │                                           │
         ├── Image ────────────────────►┌─────────────────────────┐
         │                              │ ImageExtractor           │
         │                              │ Uses: SkiaSharp resize   │
         │                              │ + Vision LLM (base64)    │
         │                              │ Outputs: description,    │
         │                              │  detected objects, text   │
         │                              └────────────┬─────────────┘
         │                                           │
         ├── Text ─────────────────────►┌────────────────────────┐
         │                              │ TextExtractor           │
         │                              │ Uses: File.ReadAllText  │
         │                              │ Outputs: full text      │
         │                              └────────────┬────────────┘
         │                                           │
         └── DOCX ─────────────────────►┌────────────────────────┐
                                        │ DocxExtractor           │
                                        │ Uses: OpenXml SDK       │
                                        │ Outputs: text, headings,│
                                        │  tables, images         │
                                        └────────────┬────────────┘
                                                     │
                                                     ▼
                                        ┌────────────────────────┐
                                        │  ClassifyDocument      │
                                        │  Command               │
                                        │  LLM: What type is     │
                                        │  this? Invoice? Recipe? │
                                        │  Outputs: DocumentType, │
                                        │  tags, confidence       │
                                        └────────────┬────────────┘
                                                     │
                                                     ▼
                                        ┌────────────────────────┐
                                        │  ExtractStructured     │
                                        │  Data (Skill-based)    │
                                        │  Load SKILL.md for     │
                                        │  detected DocumentType │
                                        │  LLM: Extract fields   │
                                        │  Outputs: JSON struct  │
                                        └────────────┬────────────┘
                                                     │
                                                     ▼
                                        ┌────────────────────────┐
                                        │  StoreProcessedFile    │
                                        │  Command               │
                                        │  → SQLite (structured) │
                                        │  → Vector DB (embeddings)│
                                        │  → Move file to dest   │
                                        └────────────────────────┘
```

### 5.3 RAG Query Flow

```
User types: "How much did I pay in water bills this month?"
        │
        ▼
┌──────────────────┐
│  Parse Query     │ Extract: intent=aggregation, tag=invoices,
│                  │ filter=water, timeRange=thisMonth
└────────┬─────────┘
         │
         ├──► SQL Search: SELECT * FROM ProcessedFiles
         │    WHERE Tag='invoices' AND ExtractedJson LIKE '%water%'
         │    AND ProcessedAt >= @monthStart
         │
         ├──► Vector Search: semantic similarity on
         │    "water bill payment" embedding
         │
         ▼
┌──────────────────┐
│  Hybrid Fusion   │ RRF (Reciprocal Rank Fusion) of SQL + Vector results
│                  │ Deduplicate, rank by relevance
└────────┬─────────┘
         │
         ▼
┌──────────────────┐
│  RAG Generation  │ LLM prompt with retrieved documents as context:
│                  │ "Based on these invoices: [doc1, doc2, ...]
│                  │  Answer: How much did the user pay in water bills?"
└────────┬─────────┘
         │
         ▼
┌──────────────────┐
│  Response        │ "You paid $45.20 in water bills this month.
│                  │  - April 3: City Water Co. - $45.20 (invoice #1234)"
└──────────────────┘
```

### 5.4 Shortcode Quick Queries

| Shortcode | Expansion | Example |
|-----------|-----------|---------|
| `#invoices` | Filter by tag: invoices | `#invoices from last month` |
| `#receipts` | Filter by tag: receipts | `#receipts over $100` |
| `#recipes` | Filter by tag: recipes | `#recipes with chicken` |
| `#photos` | Filter by tag: photos | `#photos from beach` |
| `@today` | Time filter: today | `#invoices @today` |
| `@thisweek` | Time filter: this week | `#receipts @thisweek` |
| `@thismonth` | Time filter: this month | Show all `@thismonth` |
| `@lastyear` | Time filter: last year | Total spending `@lastyear` |

---

## 6. Data Model

### Core Tables (SQLite via EF Core)

```csharp
// ProcessedFile — the central record for each processed file
public class ProcessedFile
{
    public Guid Id { get; set; }
    
    // Source info
    public string OriginalFileName { get; set; } = "";
    public string OriginalFilePath { get; set; } = "";
    public string ProcessedFilePath { get; set; } = "";   // Destination after processing
    public string FileHash { get; set; } = "";             // SHA256 for dedup
    public long FileSizeBytes { get; set; }
    public string MimeType { get; set; } = "";
    
    // Classification
    public FileCategory FileCategory { get; set; }         // PDF, Image, Text, DOCX
    public DocumentType DocumentType { get; set; }          // Invoice, Receipt, Recipe, Photo, etc.
    public string PrimaryTag { get; set; } = "";            // "invoices", "recipes", etc.
    public List<FileTag> Tags { get; set; } = [];
    public float ClassificationConfidence { get; set; }
    
    // Extraction
    public string Summary { get; set; } = "";               // Short summary for quick search
    public string FullExtraction { get; set; } = "";        // Complete extracted text
    public string StructuredDataJson { get; set; } = "";    // Type-specific JSON (invoice fields, recipe ingredients, etc.)
    public string ExtractionModelUsed { get; set; } = "";
    
    // Embeddings
    public byte[]? SummaryEmbedding { get; set; }           // float[] → byte[]
    public byte[]? FullTextEmbedding { get; set; }
    
    // Processing metadata
    public ProcessingStatus Status { get; set; }
    public string? ProcessingError { get; set; }
    public int ProcessingAttempts { get; set; }
    public TimeSpan ProcessingDuration { get; set; }
    public DateTime DetectedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    
    // Versioning (for corrections)
    public int ExtractionVersion { get; set; } = 1;
    public string? CorrectionNotes { get; set; }
}

// FileTag — many-to-many tags
public class FileTag
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";           // "invoices", "water-bills", "2026-Q2"
    public string Category { get; set; } = "";       // "document-type", "vendor", "time-period", "custom"
    public bool IsUserDefined { get; set; }           // vs. LLM-suggested
    public Guid ProcessedFileId { get; set; }
    public ProcessedFile ProcessedFile { get; set; } = null!;
}

// ProcessingJob — saga state for Wolverine
public class ProcessingJob
{
    public Guid Id { get; set; }
    public string FilePath { get; set; } = "";
    public ProcessingStatus Status { get; set; }
    public string? CurrentStep { get; set; }          // "detecting", "extracting", etc.
    public string? SelectedSkill { get; set; }
    public string? ErrorMessage { get; set; }
    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

// SkillVersion — tracks skill improvements from corrections
public class SkillVersion
{
    public Guid Id { get; set; }
    public string SkillName { get; set; } = "";       // "pdf-invoice-processor"
    public int Version { get; set; } = 1;
    public string InstructionsSnapshot { get; set; } = "";  // SKILL.md content at this version
    public string? CorrectionsTrained { get; set; }         // JSON array of corrections applied
    public DateTime CreatedAt { get; set; }
}

// UserConfiguration — persisted wizard settings
public class UserConfiguration
{
    public Guid Id { get; set; }
    public string LlmProvider { get; set; } = "";     // "openai", "ollama", "llamasharp"
    public string LlmConfigJson { get; set; } = "";   // Provider-specific settings
    public string SourceFolder { get; set; } = "";
    public string ProcessedFolder { get; set; } = "";
    public string FailedFolder { get; set; } = "";
    public string ExpectedTagsJson { get; set; } = "[]";  // User-defined expected document types
    public bool UseSeparateModels { get; set; }
    public string? VisionModel { get; set; }
    public string? TextModel { get; set; }
    public string? EmbeddingModel { get; set; }
    public DateTime ConfiguredAt { get; set; }
}
```

### Structured Extraction JSON Examples

```json
// Invoice extraction (StructuredDataJson for DocumentType.Invoice)
{
    "vendor": "City Water Company",
    "invoiceNumber": "INV-2026-1234",
    "invoiceDate": "2026-04-01",
    "dueDate": "2026-04-30",
    "totalAmount": 45.20,
    "currency": "USD",
    "lineItems": [
        { "description": "Water usage - March 2026", "quantity": 1, "unitPrice": 38.50 },
        { "description": "Service fee", "quantity": 1, "unitPrice": 6.70 }
    ],
    "paymentStatus": "unpaid",
    "accountNumber": "ACC-789456"
}

// Receipt extraction
{
    "store": "Whole Foods Market",
    "receiptDate": "2026-04-10",
    "totalAmount": 87.43,
    "currency": "USD",
    "paymentMethod": "Visa ending 4242",
    "items": [
        { "name": "Organic Chicken Breast", "quantity": 2, "price": 12.99 },
        { "name": "Avocados (bag)", "quantity": 1, "price": 4.99 },
        { "name": "Sourdough Bread", "quantity": 1, "price": 5.49 }
    ],
    "taxAmount": 3.21
}

// Recipe extraction
{
    "title": "Classic Carbonara",
    "cuisine": "Italian",
    "servings": 4,
    "prepTime": "10 minutes",
    "cookTime": "20 minutes",
    "ingredients": [
        { "item": "Spaghetti", "amount": "400g" },
        { "item": "Guanciale", "amount": "200g" },
        { "item": "Pecorino Romano", "amount": "100g" },
        { "item": "Eggs", "amount": "4" },
        { "item": "Black pepper", "amount": "to taste" }
    ],
    "steps": [
        "Cook pasta in salted water until al dente",
        "Crisp guanciale in a pan",
        "Mix eggs with grated pecorino",
        "Toss drained pasta with guanciale, remove from heat",
        "Add egg mixture, toss quickly to coat without scrambling"
    ]
}

// Photo cataloging
{
    "description": "A family at the beach during sunset",
    "people": ["adult male", "adult female", "child (~5 years)"],
    "location": "beach, coastal area",
    "scene": "outdoor, sunset, recreational",
    "objects": ["beach towel", "sandcastle", "sunglasses"],
    "mood": "happy, relaxed",
    "season": "summer",
    "colors": ["orange", "blue", "golden"],
    "suggestedTags": ["family", "beach", "sunset", "summer-2026"]
}

// Whitepaper extraction
{
    "title": "Advances in Transformer Architecture for Edge Deployment",
    "authors": ["Jane Smith", "John Doe"],
    "published": "2026-03",
    "abstract": "This paper presents a novel approach to...",
    "sections": [
        { "title": "Introduction", "summary": "Overview of transformer model challenges on edge devices..." },
        { "title": "Methodology", "summary": "Proposed pruning technique combined with quantization..." },
        { "title": "Results", "summary": "40% reduction in model size with only 2% accuracy loss..." },
        { "title": "Conclusion", "summary": "Edge deployment is viable with the proposed approach..." }
    ],
    "keyFindings": [
        "40% model size reduction with 2% accuracy loss",
        "Inference latency reduced by 60% on ARM processors",
        "Compatible with existing ONNX runtime"
    ],
    "references": 47
}
```

---

## 7. Milestone Checklist

### MVP (Phase 1) Target Deliverables

- [ ] Solution structure created with all projects
- [ ] LLM abstraction layer with at least Ollama provider working
- [ ] Terminal.Gui wizard for first-time configuration
- [ ] FileSystemWatcher integration with debounce
- [ ] File type detection (MIME + extension)
- [ ] PDF text extraction with PdfPig
- [ ] Image description via Vision LLM
- [ ] Plain text file reading
- [ ] LLM-based document classification (invoice, receipt, recipe, etc.)
- [ ] Structured data extraction with skill-based prompts
- [ ] SQLite database with EF Core (ProcessedFile, FileTag tables)
- [ ] Vector embeddings storage (sqlite-vec)
- [ ] Basic RAG chat interface in Terminal.Gui
- [ ] Hybrid retrieval (SQL keyword + vector similarity)
- [ ] Serilog structured logging
- [ ] Unit tests for extractors and classification
- [ ] Cross-platform build verification (Windows + Linux)

---

## 8. Risk Register

| Risk | Impact | Mitigation |
|------|--------|------------|
| Small LLMs produce poor extraction quality | High | Configurable models; skill prompts optimized for small models; user correction loop |
| LlamaSharp model download size (2-8GB) | Medium | Show progress bar; allow pre-downloaded models; suggest smaller models |
| sqlite-vec availability on all platforms | Medium | Fallback to brute-force cosine similarity in C# if extension not available |
| Terminal.Gui complexity for advanced layouts | Medium | Start simple, iterate; consider Spectre.Console for simpler scenarios |
| GPU memory exhaustion during processing | High | GPU gate (semaphore); queue processing; system load monitoring |
| File locking during processing on Windows | Medium | Copy file to temp directory before processing; retry with backoff |
| Vision model quality on small models | High | Support split models (cheap vision + better text); allow cloud fallback |
