using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Application.Processing;
using FileSentinel.Domain;
using Microsoft.Extensions.Logging;

namespace FileSentinel.Application.Features.FileProcessing.Saga;

public class FileProcessingSaga : Wolverine.Saga
{
    public Guid Id { get; set; }
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FileHash { get; set; } = "";
    public bool ForceReprocess { get; set; }
    public string? PreferredDocumentType { get; set; }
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
    public string? FailedStep { get; set; }
    public Guid? ProcessedFileId { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.UtcNow;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public int RetryCount { get; set; }
    public Dictionary<string, TimeSpan> StepTimings { get; set; } = [];

    public static (FileProcessingSaga, DetectFileTypeCommand) Start(
        FileDetectedEvent @event,
        ILogger<FileProcessingSaga> logger)
    {
        var state = new FileProcessingSaga
        {
            Id = Guid.NewGuid(),
            FilePath = @event.FilePath,
            FileName = @event.FileName,
            ForceReprocess = @event.ForceReprocess,
            PreferredDocumentType = @event.PreferredDocumentType,
            DetectedAt = @event.DetectedAt,
            StartedAt = DateTime.UtcNow,
            Status = ProcessingStatus.Detected
        };

        logger.LogInformation("Starting file processing saga {SagaId} for {File}", state.Id, state.FileName);

        return (state, new DetectFileTypeCommand(state.Id, @event.FilePath, @event.ForceReprocess, @event.PreferredDocumentType));
    }

    public ExtractFileContentCommand Handle(FileTypeIdentifiedEvent @event, ILogger<FileProcessingSaga> logger)
    {
        FileCategory = @event.Category;
        MimeType = @event.MimeType;
        FileHash = @event.FileHash;

        logger.LogInformation(
            "File {FileName} identified as {Category}, starting extraction",
            FileName, @event.Category);

        return new ExtractFileContentCommand(Id, FilePath, @event.Category);
    }

    public ClassifyDocumentCommand Handle(ExtractionCompletedEvent @event, ILogger<FileProcessingSaga> logger)
    {
        ExtractedText = @event.ExtractedText;

        logger.LogInformation(
            "Extraction complete for {FileName} ({Length} chars), classifying...",
            FileName, @event.ExtractedText.Length);

        return new ClassifyDocumentCommand(Id, @event.ExtractedText, FilePath);
    }

    public ExtractStructuredDataCommand Handle(ClassificationCompletedEvent @event, ILogger<FileProcessingSaga> logger)
    {
        DocumentType = @event.DocumentType;
        ClassificationConfidence = @event.Confidence;
        SkillName = @event.SkillName;

        logger.LogInformation(
            "File {FileName} classified as {Type} (confidence: {Confidence:P0}), using skill {Skill}",
            FileName, @event.DocumentType, @event.Confidence, @event.SkillName);

        return new ExtractStructuredDataCommand(
            Id,
            ExtractedText,
            FilePath,
            @event.DocumentType,
            @event.SkillName);
    }

    public StoreProcessedFileCommand Handle(StructuredDataExtractedEvent @event, ILogger<FileProcessingSaga> logger)
    {
        StructuredDataJson = @event.StructuredJson;
        ConfidenceDataJson = @event.ConfidenceDataJson;
        Summary = @event.Summary;
        Tags = @event.Tags;

        logger.LogInformation(
            "Structured extraction complete for {FileName}, storing...",
            FileName);

        return new StoreProcessedFileCommand(Id);
    }

    public void Handle(FileStoredEvent @event, ILogger<FileProcessingSaga> logger)
    {
        ProcessedFileId = @event.ProcessedFileId;
        CompletedAt = DateTime.UtcNow;
        Status = ProcessingStatus.Completed;

        logger.LogInformation(
            "File {FileName} stored successfully as {ProcessedFileId}",
            FileName, @event.ProcessedFileId);

        MarkCompleted();
    }

    public MoveToFailedFolderCommand? Handle(FileProcessingFailedEvent @event, ILogger<FileProcessingSaga> logger)
    {
        ErrorMessage = @event.Error;
        FailedStep = @event.Step;
        CompletedAt = DateTime.UtcNow;
        Status = ProcessingStatus.Failed;
        RetryCount++;

        if (@event.Error.StartsWith("Duplicate file:", StringComparison.Ordinal))
        {
            logger.LogWarning(
                "File {FileName} skipped at step {Step}: {Error}",
                FileName, @event.Step, @event.Error);
        }
        else
        {
            logger.LogError(
                "File {FileName} failed at step {Step}: {Error}",
                FileName, @event.Step, @event.Error);
        }

        MarkCompleted();

        if (!@event.MoveToFailedFolder)
            return null;

        return new MoveToFailedFolderCommand(Id, @event.FilePath, @event.Error);
    }

    public FileProcessingState ToState()
        => new()
        {
            Id = Id,
            FilePath = FilePath,
            FileName = FileName,
            FileHash = FileHash,
            ForceReprocess = ForceReprocess,
            PreferredDocumentType = PreferredDocumentType,
            FileCategory = FileCategory,
            MimeType = MimeType,
            ExtractedText = ExtractedText,
            DocumentType = DocumentType,
            ClassificationConfidence = ClassificationConfidence,
            SkillName = SkillName,
            StructuredDataJson = StructuredDataJson,
            ConfidenceDataJson = ConfidenceDataJson,
            Summary = Summary,
            Tags = [.. Tags],
            Status = Status,
            ErrorMessage = ErrorMessage,
            FailedStep = FailedStep,
            ProcessedFileId = ProcessedFileId,
            DetectedAt = DetectedAt,
            StartedAt = StartedAt,
            CompletedAt = CompletedAt,
            RetryCount = RetryCount,
            StepTimings = new Dictionary<string, TimeSpan>(StepTimings)
        };

    public void Apply(FileProcessingState state)
    {
        FilePath = state.FilePath;
        FileName = state.FileName;
        FileHash = state.FileHash;
        ForceReprocess = state.ForceReprocess;
        PreferredDocumentType = state.PreferredDocumentType;
        FileCategory = state.FileCategory;
        MimeType = state.MimeType;
        ExtractedText = state.ExtractedText;
        DocumentType = state.DocumentType;
        ClassificationConfidence = state.ClassificationConfidence;
        SkillName = state.SkillName;
        StructuredDataJson = state.StructuredDataJson;
        ConfidenceDataJson = state.ConfidenceDataJson;
        Summary = state.Summary;
        Tags = [.. state.Tags];
        Status = state.Status;
        ErrorMessage = state.ErrorMessage;
        FailedStep = state.FailedStep;
        ProcessedFileId = state.ProcessedFileId;
        DetectedAt = state.DetectedAt;
        StartedAt = state.StartedAt;
        CompletedAt = state.CompletedAt;
        RetryCount = state.RetryCount;
        StepTimings = new Dictionary<string, TimeSpan>(state.StepTimings);
    }
}
