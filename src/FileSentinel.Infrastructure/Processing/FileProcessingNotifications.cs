using FileSentinel.Application.Processing;

namespace FileSentinel.Infrastructure.Processing;

public sealed class FileProcessingNotifications
{
    public event Action<string>? FileDetected;
    public event Action<string, bool, string?>? FileProcessed;
    public event Action<FileProcessingState>? ProcessingStateChanged;

    public void NotifyFileDetected(string filePath)
        => FileDetected?.Invoke(filePath);

    public void NotifyFileProcessed(string filePath, bool success, string? error)
        => FileProcessed?.Invoke(filePath, success, error);

    public void NotifyProcessingStateChanged(FileProcessingState state)
        => ProcessingStateChanged?.Invoke(Clone(state));

    private static FileProcessingState Clone(FileProcessingState state)
        => new()
        {
            Id = state.Id,
            FilePath = state.FilePath,
            FileName = state.FileName,
            FileHash = state.FileHash,
            ForceReprocess = state.ForceReprocess,
            FileCategory = state.FileCategory,
            MimeType = state.MimeType,
            ExtractedText = state.ExtractedText,
            DocumentType = state.DocumentType,
            ClassificationConfidence = state.ClassificationConfidence,
            SkillName = state.SkillName,
            StructuredDataJson = state.StructuredDataJson,
            ConfidenceDataJson = state.ConfidenceDataJson,
            Summary = state.Summary,
            Tags = [.. state.Tags],
            Status = state.Status,
            ErrorMessage = state.ErrorMessage,
            FailedStep = state.FailedStep,
            ProcessedFileId = state.ProcessedFileId,
            DetectedAt = state.DetectedAt,
            StartedAt = state.StartedAt,
            CompletedAt = state.CompletedAt,
            RetryCount = state.RetryCount,
            StepTimings = new Dictionary<string, TimeSpan>(state.StepTimings)
        };
}
