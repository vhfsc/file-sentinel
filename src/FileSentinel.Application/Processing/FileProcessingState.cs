using FileSentinel.Domain;

namespace FileSentinel.Application.Processing;

public class FileProcessingState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FilePath { get; set; } = "";
    public FileCategory FileCategory { get; set; }
    public string MimeType { get; set; } = "";
    public string ExtractedText { get; set; } = "";
    public string DocumentType { get; set; } = WellKnownDocumentTypes.Unknown;
    public double ClassificationConfidence { get; set; }
    public string SkillName { get; set; } = "";
    public string StructuredDataJson { get; set; } = "{}";
    public string ConfidenceDataJson { get; set; } = "{}";
    public string Summary { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public ProcessingStatus Status { get; set; } = ProcessingStatus.Detected;
    public string? ErrorMessage { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public int RetryCount { get; set; }

    /// <summary>Per-step timing for metrics dashboard.</summary>
    public Dictionary<string, TimeSpan> StepTimings { get; set; } = [];
}
