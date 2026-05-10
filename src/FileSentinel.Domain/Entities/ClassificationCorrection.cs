namespace FileSentinel.Domain;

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
