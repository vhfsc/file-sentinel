namespace FileSentinel.Domain;

public class FileTag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProcessedFileId { get; set; }
    public required string Name { get; set; }
    public TagSource Source { get; set; } = TagSource.Ai;

    public ProcessedFile ProcessedFile { get; set; } = null!;
}
