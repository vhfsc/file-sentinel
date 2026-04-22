using System.ComponentModel.DataAnnotations;
using FileSentinel.Domain;

namespace FileSentinel.Application.Configuration;

public class LlmOptions
{
    public const string Section = "Llm";

    [Required]
    public LlmProviderType Provider { get; set; } = LlmProviderType.Ollama;

    [Required]
    public string TextModel { get; set; } = "qwen3:4b-instruct";

    public string? VisionModel { get; set; } = "qwen3-vl:2b-instruct";

    [Required]
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    public bool UseSeparateModels { get; set; } = true;

    // Ollama
    public string OllamaUrl { get; set; } = "http://localhost:11434";

    // OpenAI
    public string? OpenAiUrl { get; set; }
    public string? OpenAiApiKey { get; set; }

    /// <summary>
    /// Context window size for Ollama requests (num_ctx parameter).
    /// Ollama defaults to 2048 which truncates large documents.
    /// Set higher for FAQ/document Q&amp;A use cases.
    /// </summary>
    public int OllamaContextSize { get; set; } = 8192;

    // LlamaSharp
    public string ModelDirectory { get; set; } = "./models";
    public string ModelFileName { get; set; } = "";
    public string? EmbeddingModelFileName { get; set; }
    public int GpuLayerCount { get; set; } = -1;
    public uint ContextSize { get; set; } = 2048;
}

public class ProcessingOptions
{
    public const string Section = "Processing";

    public int MaxConcurrentFiles { get; set; } = 1;
    public int MaxRetryCount { get; set; } = 3;
    public int PollIntervalSeconds { get; set; } = 5;
    public float MinClassificationConfidence { get; set; } = 0.6f;
    public string SkillsDirectory { get; set; } = "./skills";
    public bool EnableHotReload { get; set; } = true;

    /// <summary>
    /// List of skill names that are disabled and should not be loaded.
    /// Skill names match the "name" field in skill YAML frontmatter (e.g., "recipe-extractor").
    /// </summary>
    public string[] DisabledSkills { get; set; } = [];

    /// <summary>
    /// Enable vision-based Q&A extraction for FAQ/table-structured PDF documents.
    /// Uses the vision model to extract Q&A pairs from page images instead of regex on text.
    /// WARNING: Very slow on low VRAM (2+ min/page). Prefer text-based extraction.
    /// </summary>
    public bool EnableVisionQAExtraction { get; set; } = false;

    /// <summary>
    /// Temperature for text extraction, classification, and structured data extraction.
    /// Lower = more deterministic. Default 0.2 for factual extraction.
    /// </summary>
    public float ExtractionTemperature { get; set; } = 0.2f;

    /// <summary>
    /// Temperature for vision model calls (OCR, image analysis).
    /// Keep low for faithful text extraction. Default 0.1.
    /// </summary>
    public float VisionTemperature { get; set; } = 0.1f;
}

public class StorageOptions
{
    public const string Section = "Storage";

    [Required]
    public string DatabasePath { get; set; } = "./data/filesentinel.db";

    [Required]
    public string VectorDatabasePath { get; set; } = "./data/vectors.db";
}

public class WatcherOptions
{
    public const string Section = "Watcher";

    public string SourceFolder { get; set; } = "";
    public string ProcessedFolder { get; set; } = "_processed";
    public string FailedFolder { get; set; } = "_failed";
    public string[] IgnorePatterns { get; set; } = [".*", "Thumbs.db", "desktop.ini"];
    public int DebounceMilliseconds { get; set; } = 2000;
    public bool IncludeSubdirectories { get; set; } = false;
    public string[] ExcludeFolders { get; set; } = ["_processed", "_failed"];

    /// <summary>
    /// Allowed file extensions (e.g., ".pdf", ".jpg", ".docx"). Empty = all supported types allowed.
    /// </summary>
    public string[] AllowedExtensions { get; set; } = [];

    /// <summary>
    /// When true, processed files stay in their original location instead of being moved
    /// to the ProcessedFolder. The pipeline checks the file hash to avoid reprocessing.
    /// Failed files also stay in place (not moved to FailedFolder).
    /// </summary>
    public bool KeepFilesInPlace { get; set; } = true;
    
    /// <summary>
    /// When true, the watcher will start automatically on application launch
    /// if a valid SourceFolder is configured. This only applies to interactive
    /// launches; service host auto-start is controlled separately.
    /// </summary>
    public bool AutoStartOnLaunch { get; set; } = false;
}

public class RagOptions
{
    public const string Section = "Rag";

    public int MaxRetrievedDocuments { get; set; } = 5;
    public int MaxContextTokens { get; set; } = 4000;
    public double MinSimilarityScore { get; set; } = 0.3;
    public double SqlWeight { get; set; } = 0.4;
    public double VectorWeight { get; set; } = 0.6;
    public float ChatTemperature { get; set; } = 0.1f;
    public int ConversationTargetLookbackTurns { get; set; } = 6;
    public string SystemPromptAddendum { get; set; } = "";

    /// <summary>
    /// Maximum number of chunks to inject into the LLM prompt per file.
    /// Small models (4B-7B) degrade with more than 3 chunks of context.
    /// </summary>
    public int MaxChunksPerFile { get; set; } = 3;

    // Phase 4: Query Preprocessing
    public bool EnableQueryPreprocessing { get; set; } = true;

    // Phase 5: Re-Ranking
    public bool EnableReRanking { get; set; } = true;
    public int ReRankTopN { get; set; } = 5;

    // Phase 6: Adaptive Weights
    public bool EnableAdaptiveWeights { get; set; } = true;

    // Phase 3: Internal Search Tags
    public bool EnableInternalSearchTags { get; set; } = true;
}

public class ServiceOptions
{
    public const string Section = "Service";

    public bool PauseOnHighLoad { get; set; } = true;
    public float CpuThresholdPercent { get; set; } = 80f;
    public float GpuThresholdPercent { get; set; } = 90f;
}

public class WebhookOptions
{
    public const string Section = "Webhooks";

    public bool Enabled { get; set; } = false;
    public List<WebhookEndpoint> Endpoints { get; set; } = [];
}

public class WebhookEndpoint
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string? AuthToken { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
    public List<string> Events { get; set; } = []; // e.g. "file.processed", "file.failed"
    public List<string> DocumentTypeFilter { get; set; } = []; // empty = all types
}
