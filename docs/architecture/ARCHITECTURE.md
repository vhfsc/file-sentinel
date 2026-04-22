# File Sentinel — System Architecture

**Date:** 2026-04-12  
**References:** ADR-001 (Vertical Slice), ADR-006 (Wolverine Saga), ADR-014 (Multi-Agent Pipeline), ADR-017 (AI Integration)

---

## 1. High-Level Architecture

```
┌─────────────────────────────────────────────────────────────────────────────┐
│                          FILE SENTINEL SYSTEM                               │
│                                                                             │
│  ┌────────────────┐    ┌─────────────────────────────────────────────────┐  │
│  │   Console App  │    │                  Core Engine                     │  │
│  │  (Terminal.Gui)│    │                                                  │  │
│  │                │    │  ┌──────────┐  ┌──────────────┐  ┌───────────┐  │  │
│  │  ┌──────────┐ │    │  │  File    │  │  Processing  │  │   RAG     │  │  │
│  │  │  Wizard  │ │    │  │  Watcher │─►│  Pipeline    │─►│  Engine   │  │  │
│  │  │  View    │ │    │  │  Service │  │  (Wolverine  │  │  (Query + │  │  │
│  │  └──────────┘ │    │  │          │  │   Saga)      │  │  Retrieve │  │  │
│  │  ┌──────────┐ │    │  └──────────┘  └──────┬───────┘  │  + Gen)   │  │  │
│  │  │Dashboard │ │    │                       │           └─────┬─────┘  │  │
│  │  │  View    │ │◄───┤  ┌──────────┐  ┌──────▼───────┐       │        │  │
│  │  └──────────┘ │    │  │   LLM    │  │    Skill     │       │        │  │
│  │  ┌──────────┐ │    │  │ Abstract │◄─┤   Registry   │       │        │  │
│  │  │  Chat    │ │    │  │  Layer   │  │  (SKILL.md)  │       │        │  │
│  │  │  View    │─┼────┤  └─────┬────┘  └──────────────┘       │        │  │
│  │  └──────────┘ │    │        │                               │        │  │
│  │  ┌──────────┐ │    │  ┌─────▼────────────────────────┐     │        │  │
│  │  │  File    │ │    │  │       LLM Providers           │     │        │  │
│  │  │  Browser │ │    │  │                               │     │        │  │
│  │  └──────────┘ │    │  │ ┌─────────┐ ┌──────┐ ┌─────┐│     │        │  │
│  └────────────────┘    │  │ │ OpenAI  │ │Ollama│ │Llama││     │        │  │
│                        │  │ │Compatible│ │Sharp │ │Sharp││     │        │  │
│  ┌────────────────┐    │  │ └─────────┘ └──────┘ └─────┘│     │        │  │
│  │ Background     │    │  └──────────────────────────────┘     │        │  │
│  │ Service        │    │                                       │        │  │
│  │ (FileWatcher   │────┤  ┌────────────────────────────────────▼──────┐ │  │
│  │  + Processing) │    │  │            Storage Layer                   │ │  │
│  └────────────────┘    │  │  ┌──────────────┐  ┌───────────────────┐ │ │  │
│                        │  │  │   SQLite      │  │   sqlite-vec      │ │ │  │
│                        │  │  │   (EF Core)   │  │   (Embeddings)    │ │ │  │
│                        │  │  └──────────────┘  └───────────────────┘ │ │  │
│                        │  └──────────────────────────────────────────┘ │  │
│                        └─────────────────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────────────────────┘
```

---

## 2. Component Design

### 2.1 LLM Abstraction Layer (Provider-Agnostic)

> See [LLM-ABSTRACTION.md](LLM-ABSTRACTION.md) for full design

The system **never** directly references OllamaSharp, OpenAI SDK, or LlamaSharp in business logic. All LLM interactions go through `Microsoft.Extensions.AI` interfaces:

```csharp
// Application layer only knows these interfaces
public interface ILlmService
{
    Task<string> GenerateAsync(string systemPrompt, string userMessage, CancellationToken ct);
    Task<string> GenerateJsonAsync(string systemPrompt, string userMessage, CancellationToken ct);
    Task<string> GenerateWithVisionAsync(string systemPrompt, string userMessage, 
        byte[] imageBytes, string mimeType, CancellationToken ct);
    bool SupportsVision { get; }
    string ModelName { get; }
}

public interface IEmbeddingService
{
    Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct);
    Task<float[][]> GenerateBatchEmbeddingsAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

// Infrastructure layer provides implementations
// Resolved at startup based on UserConfiguration.LlmProvider
```

### 2.2 File Processing Pipeline

> See [FILE-PROCESSING-PIPELINE.md](FILE-PROCESSING-PIPELINE.md) for full Wolverine Saga design

The pipeline is a Wolverine Saga that manages the lifecycle of each file from detection to storage:

```csharp
public class FileProcessingSaga : Saga<FileProcessingState>
{
    // Step 1: File detected → identify type
    public static (FileProcessingState, DetectFileTypeCommand) Start(FileDetectedEvent @event);
    
    // Step 2: Type identified → extract content
    public ExtractFileContentCommand Handle(FileTypeIdentifiedEvent @event, FileProcessingState state);
    
    // Step 3: Content extracted → classify document
    public ClassifyDocumentCommand Handle(ExtractionCompletedEvent @event, FileProcessingState state);
    
    // Step 4: Document classified → extract structured data with skill
    public ExtractStructuredDataCommand Handle(ClassificationCompletedEvent @event, FileProcessingState state);
    
    // Step 5: Structured data extracted → store everything
    public StoreProcessedFileCommand Handle(StructuredDataExtractedEvent @event, FileProcessingState state);
    
    // Step 6: Stored → complete saga
    public void Handle(FileStoredEvent @event, FileProcessingState state);
    
    // Compensation handlers
    public RollbackExtractionCommand Handle(FileProcessingFailedEvent @event, FileProcessingState state);
}
```

### 2.3 Skill System

> See [SKILLS-CATALOG.md](../skills/SKILLS-CATALOG.md) for all skill definitions

Skills follow ADR-015 (SKILL.md standard). Each skill defines:
- What file type/document type it handles
- LLM instructions for extraction
- Expected output JSON schema
- Tools it needs (if any)

```
Skills/
├── document-classifier/       # Determines document type from raw content
│   └── SKILL.md
├── pdf-invoice-processor/     # Extracts invoice fields from PDF text
│   └── SKILL.md
├── pdf-whitepaper-processor/  # Summarizes whitepaper sections
│   └── SKILL.md
├── image-receipt-processor/   # Vision LLM extracts receipt data from images
│   └── SKILL.md
├── image-cataloger/           # Tags photos: people, scenes, objects
│   └── SKILL.md
├── text-recipe-processor/     # Extracts recipe structure from text
│   └── SKILL.md
├── text-general-processor/    # General text summarization
│   └── SKILL.md
└── docx-processor/            # Extracts structured content from Word docs
    └── SKILL.md
```

### 2.4 RAG Engine

> See [RAG-SYSTEM.md](RAG-SYSTEM.md) for full design

Hybrid retrieval combining SQL keyword search with vector similarity:

```csharp
public class HybridRetrievalService : IRetrievalService
{
    public async Task<IReadOnlyList<RetrievedDocument>> RetrieveAsync(
        RagQuery query, CancellationToken ct)
    {
        // 1. Parse query (shortcodes, time filters, tag filters)
        var parsed = _queryParser.Parse(query.UserMessage);
        
        // 2. SQL retrieval (keyword + tag + time filters)
        var sqlResults = await _sqlRetriever.SearchAsync(parsed, ct);
        
        // 3. Vector retrieval (semantic similarity)
        var embedding = await _embeddingService.GenerateEmbeddingAsync(parsed.SemanticQuery, ct);
        var vectorResults = await _vectorStore.SimilaritySearchAsync(embedding, limit: 10, ct);
        
        // 4. Reciprocal Rank Fusion
        return RankFusion.Merge(sqlResults, vectorResults, weights: (sql: 0.4, vector: 0.6));
    }
}
```

### 2.5 Background Service

> See [BACKGROUND-SERVICE.md](BACKGROUND-SERVICE.md) for full design

```csharp
public class FileProcessingWorker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            // Check system load before processing
            if (await _loadMonitor.IsSystemBusyAsync())
            {
                _logger.LogInformation("System under load, deferring processing");
                await Task.Delay(TimeSpan.FromMinutes(1), ct);
                continue;
            }
            
            // Check for pending files
            var pending = await _fileQueue.GetNextPendingAsync(ct);
            if (pending is not null)
            {
                await _messageBus.InvokeAsync(new ProcessFileCommand(pending.FilePath), ct);
            }
            
            await Task.Delay(TimeSpan.FromSeconds(_options.Value.PollIntervalSeconds), ct);
        }
    }
}
```

---

## 3. Dependency Injection Registration

```csharp
// Program.cs — following ADR-023 Options Pattern
public static class ServiceRegistration
{
    public static IHostBuilder ConfigureFileSentinel(this IHostBuilder builder)
    {
        builder.ConfigureServices((context, services) =>
        {
            var config = context.Configuration;
            
            // ── Options (ADR-023) ──
            services.AddOptionsWithValidateOnStart<LlmOptions>()
                .Bind(config.GetSection(LlmOptions.SectionName))
                .ValidateDataAnnotations();
            
            services.AddOptionsWithValidateOnStart<ProcessingOptions>()
                .Bind(config.GetSection(ProcessingOptions.SectionName))
                .ValidateDataAnnotations();
            
            services.AddOptionsWithValidateOnStart<StorageOptions>()
                .Bind(config.GetSection(StorageOptions.SectionName))
                .ValidateDataAnnotations();
            
            services.AddOptionsWithValidateOnStart<WatcherOptions>()
                .Bind(config.GetSection(WatcherOptions.SectionName))
                .ValidateDataAnnotations();
            
            // ── LLM Provider (resolved at runtime based on config) ──
            services.AddSingleton<ILlmProviderFactory, LlmProviderFactory>();
            services.AddSingleton<ILlmService>(sp =>
            {
                var factory = sp.GetRequiredService<ILlmProviderFactory>();
                var options = sp.GetRequiredService<IOptions<LlmOptions>>();
                return factory.Create(options.Value);
            });
            services.AddSingleton<IEmbeddingService>(sp =>
            {
                var factory = sp.GetRequiredService<ILlmProviderFactory>();
                var options = sp.GetRequiredService<IOptions<LlmOptions>>();
                return factory.CreateEmbedding(options.Value);
            });
            
            // ── GPU Gate (ADR-017) ──
            services.AddSingleton<IGpuGate, GpuGate>();
            
            // ── Database ──
            services.AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlite(config.GetConnectionString("DefaultConnection")));
            
            // ── Vector Store ──
            services.AddSingleton<IVectorStore, SqliteVecStore>();
            
            // ── Skills (ADR-015) ──
            services.AddSingleton<ISkillRegistry, SkillRegistry>();
            services.AddSingleton<ISkillDiscoveryService, SkillDiscoveryService>();
            
            // ── File Processing ──
            services.AddSingleton<IFileTypeDetector, FileTypeDetector>();
            services.AddTransient<IPdfExtractor, PdfExtractor>();
            services.AddTransient<IImageExtractor, ImageExtractor>();
            services.AddTransient<IDocxExtractor, DocxExtractor>();
            services.AddTransient<ITextExtractor, TextExtractor>();
            services.AddTransient<IDocumentClassifier, LlmDocumentClassifier>();
            
            // ── RAG ──
            services.AddTransient<IRagService, RagService>();
            services.AddTransient<IRetrievalService, HybridRetrievalService>();
            
            // ── System Monitoring ──
            services.AddSingleton<ISystemLoadMonitor, SystemLoadMonitor>();
            services.AddSingleton<IFileWatcherService, FileWatcherService>();
            
            // ── Logging (ADR-007) ──
            services.AddSerilog();
        });
        
        // ── Wolverine (ADR-001, ADR-006) ──
        builder.UseWolverine(opts =>
        {
            opts.Discovery.IncludeAssembly(typeof(ProcessFileCommand).Assembly);
            opts.Policies.AutoApplyTransactions();
        });
        
        return builder;
    }
}
```

---

## 4. Configuration Schema

```json
// appsettings.json
{
    "ConnectionStrings": {
        "DefaultConnection": "Data Source=filesentinel.db"
    },
    "Llm": {
        "Provider": "Ollama",
        "Url": "http://localhost:11434",
        "TextModel": "qwen3:4b-instruct",
        "VisionModel": "qwen3-vl:2b-instruct",
        "EmbeddingModel": "nomic-embed-text",
        "UseSeparateModels": true,
        "ApiKey": "",
        "GpuLayers": -1,
        "MaxConcurrentInferences": 1,
        "RequestTimeoutSeconds": 600,
        
        "LlamaSharp": {
            "ModelDirectory": "./models",
            "AvailableModels": [
                {
                    "Name": "qwen3-4b-instruct",
                    "Url": "https://huggingface.co/Qwen/Qwen3-4B-Instruct-GGUF/resolve/main/qwen3-4b-instruct-q4_k_m.gguf",
                    "FileSize": "2.7GB",
                    "SupportsVision": false
                },
                {
                    "Name": "qwen3-vl-2b-instruct",
                    "Url": "https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/main/qwen3-vl-2b-instruct-q4_k_m.gguf",
                    "FileSize": "1.5GB",
                    "SupportsVision": true
                }
            ]
        }
    },
    "Processing": {
        "PollIntervalSeconds": 5,
        "MaxRetries": 3,
        "TimeoutSeconds": 300,
        "MaxFileSizeMb": 100,
        "DebounceMilliseconds": 2000,
        "MoveProcessedFiles": true,
        "DeleteSourceAfterProcessing": false
    },
    "Storage": {
        "DatabasePath": "/data/filesentinel.db",
        "VectorDatabasePath": "/data/filesentinel-vectors.db",
        "ProcessedFilesPath": "./processed",
        "FailedFilesPath": "./failed"
    },
    "Watcher": {
        "SourceFolder": "",
        "ProcessedFolder": "",
        "FailedFolder": "",
        "FileExtensions": [".pdf", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".txt", ".md", ".docx", ".doc", ".csv", ".xlsx"],
        "IgnorePatterns": ["*.tmp", "~*", ".DS_Store", "Thumbs.db"],
        "ExpectedDocumentTypes": ["Invoice", "Receipt", "Recipe", "Whitepaper", "Photo"],
        "UnknownFileStrategy": "Suggest"
    },
    "Rag": {
        "MaxRetrievedDocuments": 10,
        "MinSimilarityScore": 0.5,
        "SqlWeight": 0.4,
        "VectorWeight": 0.6,
        "MaxContextTokens": 4000
    },
    "Service": {
        "RunAsService": false,
        "CpuThresholdPercent": 80,
        "GpuThresholdPercent": 90,
        "IdleCheckIntervalSeconds": 30,
        "PauseOnHighLoad": true
    },
    "Serilog": {
        "MinimumLevel": {
            "Default": "Information",
            "Override": {
                "Microsoft.EntityFrameworkCore": "Warning",
                "System.Net.Http": "Warning"
            }
        },
        "WriteTo": [
            { "Name": "Console" },
            {
                "Name": "File",
                "Args": {
                    "path": "./logs/filesentinel-.log",
                    "rollingInterval": "Day",
                    "retainedFileCountLimit": 30
                }
            }
        ]
    }
}
```

---

## 5. Options Classes

```csharp
public class LlmOptions
{
    public const string SectionName = "Llm";

    [Required]
    public string Provider { get; set; } = "Ollama";  // "OpenAI", "Ollama", "LlamaSharp"

    [Url]
    public string Url { get; set; } = "http://localhost:11434";

    [Required]
    public string TextModel { get; set; } = "qwen3:4b-instruct";

    public string? VisionModel { get; set; }
    
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    public bool UseSeparateModels { get; set; }

    public string? ApiKey { get; set; }

    public int GpuLayers { get; set; } = -1;  // -1 = all layers on GPU

    [Range(1, 10)]
    public int MaxConcurrentInferences { get; set; } = 1;

    [Range(30, 3600)]
    public int RequestTimeoutSeconds { get; set; } = 600;

    public LlamaSharpOptions LlamaSharp { get; set; } = new();
}

public class LlamaSharpOptions
{
    public string ModelDirectory { get; set; } = "./models";
    public List<ModelDefinition> AvailableModels { get; set; } = [];
}

public class ModelDefinition
{
    [Required] public string Name { get; set; } = "";
    [Required, Url] public string Url { get; set; } = "";
    public string FileSize { get; set; } = "";
    public bool SupportsVision { get; set; }
}

public class ProcessingOptions
{
    public const string SectionName = "Processing";

    [Range(1, 300)]
    public int PollIntervalSeconds { get; set; } = 5;

    [Range(1, 10)]
    public int MaxRetries { get; set; } = 3;

    [Range(30, 3600)]
    public int TimeoutSeconds { get; set; } = 300;

    [Range(1, 1000)]
    public int MaxFileSizeMb { get; set; } = 100;

    [Range(500, 10000)]
    public int DebounceMilliseconds { get; set; } = 2000;

    public bool MoveProcessedFiles { get; set; } = true;
    public bool DeleteSourceAfterProcessing { get; set; }
}

public class StorageOptions
{
    public const string SectionName = "Storage";

    [Required]
    public string DatabasePath { get; set; } = "/data/filesentinel.db";

    [Required]
    public string VectorDatabasePath { get; set; } = "/data/filesentinel-vectors.db";

    [Required]
    public string ProcessedFilesPath { get; set; } = "./processed";

    [Required]
    public string FailedFilesPath { get; set; } = "./failed";
}

public class WatcherOptions
{
    public const string SectionName = "Watcher";

    [Required]
    public string SourceFolder { get; set; } = "";

    [Required]
    public string ProcessedFolder { get; set; } = "";

    [Required]
    public string FailedFolder { get; set; } = "";

    public List<string> FileExtensions { get; set; } = [".pdf", ".png", ".jpg", ".jpeg", ".txt", ".docx"];
    public List<string> IgnorePatterns { get; set; } = ["*.tmp", "~*"];
    public List<string> ExpectedDocumentTypes { get; set; } = [];
    public string UnknownFileStrategy { get; set; } = "Suggest";  // "Suggest" or "Skip"
}

public class RagOptions
{
    public const string SectionName = "Rag";

    [Range(1, 50)]
    public int MaxRetrievedDocuments { get; set; } = 10;

    [Range(0.0, 1.0)]
    public double MinSimilarityScore { get; set; } = 0.5;

    [Range(0.0, 1.0)]
    public double SqlWeight { get; set; } = 0.4;

    [Range(0.0, 1.0)]
    public double VectorWeight { get; set; } = 0.6;

    [Range(1000, 32000)]
    public int MaxContextTokens { get; set; } = 4000;
}

public class ServiceOptions
{
    public const string SectionName = "Service";

    public bool RunAsService { get; set; }

    [Range(10, 100)]
    public int CpuThresholdPercent { get; set; } = 80;

    [Range(10, 100)]
    public int GpuThresholdPercent { get; set; } = 90;

    [Range(5, 300)]
    public int IdleCheckIntervalSeconds { get; set; } = 30;

    public bool PauseOnHighLoad { get; set; } = true;
}
```

---

## 6. Cross-Cutting Concerns

### 6.1 Logging (ADR-007)

Every file processing operation carries a correlation ID:

```csharp
public class FileProcessingHandler
{
    public async Task<Result<ProcessedFile>> Handle(ProcessFileCommand command, CancellationToken ct)
    {
        using var _ = LogContext.PushProperty("CorrelationId", command.CorrelationId);
        using var __ = LogContext.PushProperty("FileName", command.FileName);
        
        _logger.LogInformation("Starting file processing for {FileName}", command.FileName);
        // ...
    }
}
```

### 6.2 Error Handling (ADR-002, ADR-019)

All handlers return `Result<T>`. No exception-based flow control:

```csharp
public async Task<Result<ExtractionResult>> Handle(
    ExtractFileContentCommand command, CancellationToken ct)
{
    var extractor = _extractorFactory.GetExtractor(command.FileCategory);
    if (extractor is null)
        return Result.Fail($"No extractor available for {command.FileCategory}");
    
    var content = await extractor.ExtractAsync(command.FilePath, ct);
    if (string.IsNullOrWhiteSpace(content))
        return Result.Fail("Extraction produced empty content");
    
    return Result.Ok(new ExtractionResult(content, command.FileCategory));
}
```

### 6.3 GPU Gate (ADR-017)

All LLM calls go through the GPU gate to prevent VRAM thrashing:

```csharp
public class GpuGate : IGpuGate
{
    private readonly SemaphoreSlim _gate;
    
    public GpuGate(IOptions<LlmOptions> options)
    {
        _gate = new SemaphoreSlim(options.Value.MaxConcurrentInferences, 
                                  options.Value.MaxConcurrentInferences);
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await action(); }
        finally { _gate.Release(); }
    }
}
```
