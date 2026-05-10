using FileSentinel.Domain;

namespace FileSentinel.Application.Features.FileProcessing.Commands;

// ── Events ──
public record FileDetectedEvent(
    string FilePath,
    string FileName,
    DateTime DetectedAt,
    bool ForceReprocess = false,
    string? PreferredDocumentType = null);
public record FileTypeIdentifiedEvent(Guid SagaId, FileCategory Category, string MimeType, string FileHash);
public record ExtractionCompletedEvent(Guid SagaId, string ExtractedText);
public record ClassificationCompletedEvent(Guid SagaId, string DocumentType, double Confidence, string SkillName);
public record StructuredDataExtractedEvent(Guid SagaId, string StructuredJson, string ConfidenceDataJson, string Summary, List<string> Tags);
public record FileStoredEvent(Guid SagaId, Guid ProcessedFileId, string FilePath);
public record FileProcessingFailedEvent(Guid SagaId, string FilePath, string Step, string Error, bool MoveToFailedFolder = true);

// ── Commands ──
public record DetectFileTypeCommand(Guid SagaId, string FilePath, bool ForceReprocess, string? PreferredDocumentType = null);
public record ExtractFileContentCommand(Guid SagaId, string FilePath, FileCategory Category);
public record ClassifyDocumentCommand(Guid SagaId, string ExtractedText, string FilePath);
public record ExtractStructuredDataCommand(Guid SagaId, string ExtractedText, string FilePath,
    string DocumentType, string SkillName);
public record StoreProcessedFileCommand(Guid SagaId);
public record MoveToFailedFolderCommand(Guid SagaId, string FilePath, string Error);


