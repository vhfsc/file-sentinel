namespace FileSentinel.Domain;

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
