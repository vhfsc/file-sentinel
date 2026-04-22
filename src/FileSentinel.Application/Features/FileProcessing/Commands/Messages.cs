using FileSentinel.Domain;

namespace FileSentinel.Application.Features.FileProcessing.Commands;

// ── Events ──
public record FileDetectedEvent(string FilePath, DateTime DetectedAt);
public record FileTypeIdentifiedEvent(Guid SagaId, FileCategory Category, string MimeType);
public record ExtractionCompletedEvent(Guid SagaId, string ExtractedText);
public record ClassificationCompletedEvent(Guid SagaId, string DocumentType, double Confidence, string SkillName);
public record StructuredDataExtractedEvent(Guid SagaId, string StructuredJson, string Summary, List<string> Tags);
public record FileStoredEvent(Guid SagaId, Guid ProcessedFileId);
public record FileProcessingFailedEvent(Guid SagaId, string Error);

// ── Commands ──
public record DetectFileTypeCommand(Guid SagaId, string FilePath);
public record ExtractFileContentCommand(Guid SagaId, string FilePath, FileCategory Category);
public record ClassifyDocumentCommand(Guid SagaId, string ExtractedText, string FilePath);
public record ExtractStructuredDataCommand(Guid SagaId, string ExtractedText, string FilePath,
    string DocumentType, string SkillName);
public record StoreProcessedFileCommand(Guid SagaId, string FilePath, FileCategory Category,
    string DocumentType, double Confidence, string ExtractedText,
    string StructuredJson, string Summary, List<string> Tags);
public record MoveToFailedCommand(Guid SagaId, string FilePath, string Error);


