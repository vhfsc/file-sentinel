namespace FileSentinel.Domain;

/// <summary>
/// Chunk type for the parent-child hierarchical chunking pattern (Phase 2).
/// </summary>
public enum ChunkType
{
    Overview,          // File-level: summary + structured data + metadata
    StructuredData,    // JSON structured data as standalone searchable chunk
    Section,           // Page or major section boundary
    Paragraph,         // Natural paragraph within a section
    QAPair,            // Question + Answer pair (for FAQs)
    LineItem           // Individual line item from invoice/bill
}
