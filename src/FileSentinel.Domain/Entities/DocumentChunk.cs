namespace FileSentinel.Domain;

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
