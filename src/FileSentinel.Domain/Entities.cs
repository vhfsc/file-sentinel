namespace FileSentinel.Domain;

public class ProcessedFile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string OriginalFileName { get; set; }
    public required string OriginalFilePath { get; set; }
    public string? StoredFilePath { get; set; }
    public required FileCategory FileCategory { get; set; }
    public string DocumentType { get; set; } = WellKnownDocumentTypes.Unknown;
    public string PrimaryTag { get; set; } = "";
    public double ClassificationConfidence { get; set; }
    public string Summary { get; set; } = "";
    public string FullExtraction { get; set; } = "";
    public string StructuredDataJson { get; set; } = "{}";
    public string ConfidenceDataJson { get; set; } = "{}";
    public long FileSizeBytes { get; set; }
    public string FileHash { get; set; } = "";
    public ProcessingStatus Status { get; set; } = ProcessingStatus.Detected;
    public string? ErrorMessage { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }
    public TimeSpan? ProcessingDuration { get; set; }
    public string LlmProvider { get; set; } = "";
    public string LlmModel { get; set; } = "";
    public int CorrectionCount { get; set; }
    public string? CorrectionNotes { get; set; }

    // Duplicate detection
    public bool IsDuplicate { get; set; }
    public Guid? DuplicateOfId { get; set; }
    public double DuplicateSimilarity { get; set; }

    // Cross-document linking
    public string RelatedDocumentsJson { get; set; } = "[]";

    // Phase 3: Internal search tags for improved retrieval
    public string InternalSearchMetadataJson { get; set; } = "{}";

    // Phase 6: Denormalized amount for fast SQL range queries
    public decimal? ExtractedTotalAmount { get; set; }
    public string? ExtractedCurrency { get; set; }

    // Classification quality tracking
    /// <summary>Original AI-detected document type (never overwritten by user corrections).</summary>
    public string DetectedDocumentType { get; set; } = WellKnownDocumentTypes.Unknown;
    /// <summary>True when classification confidence is below the review threshold and human verification is recommended.</summary>
    public bool NeedsReview { get; set; }

    public List<FileTag> Tags { get; set; } = [];
    public List<DocumentChunk> Chunks { get; set; } = [];
}

public class FileTag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProcessedFileId { get; set; }
    public required string Name { get; set; }
    public TagSource Source { get; set; } = TagSource.Ai;

    public ProcessedFile ProcessedFile { get; set; } = null!;
}

public class ProcessingJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProcessedFileId { get; set; }
    public required string StepName { get; set; }
    public ProcessingStatus Status { get; set; } = ProcessingStatus.Detected;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }
}

public class ClassificationCorrection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProcessedFileId { get; set; }
    public string OriginalType { get; set; } = WellKnownDocumentTypes.Unknown;
    public string CorrectedType { get; set; } = WellKnownDocumentTypes.Unknown;
    public string? Notes { get; set; }
    public DateTime CorrectedAt { get; set; } = DateTime.UtcNow;

    public ProcessedFile ProcessedFile { get; set; } = null!;
}

/// <summary>
/// Represents a hierarchical chunk of a document for the parent-child RAG pattern (Phase 2).
/// Parent chunks are embedded; child chunks are retrieved via parent when a match occurs.
/// </summary>
public class DocumentChunk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ParentFileId { get; set; }
    public Guid? ParentChunkId { get; set; }
    public int ChunkIndex { get; set; }
    public ChunkType ChunkType { get; set; }
    public string Content { get; set; } = "";
    public string MetadataJson { get; set; } = "{}";
    public int TokenEstimate { get; set; }
    public bool IsEmbedded { get; set; }

    public ProcessedFile ParentFile { get; set; } = null!;
    public DocumentChunk? ParentChunk { get; set; }
    public List<DocumentChunk> ChildChunks { get; set; } = [];
}
