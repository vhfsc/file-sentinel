namespace FileSentinel.Domain;

public enum FileCategory
{
    Pdf,
    Image,
    Text,
    Docx,
    Spreadsheet,
    Unknown
}

/// <summary>
/// Common document types used as suggestions for the LLM classifier.
/// The actual DocumentType on ProcessedFile is a free-form string — the LLM
/// can return any type, including values not in this list.
/// </summary>
public static class WellKnownDocumentTypes
{
    public const string Unknown = "Unknown";
    public const string Invoice = "Invoice";
    public const string Receipt = "Receipt";
    public const string Recipe = "Recipe";
    public const string Whitepaper = "Whitepaper";
    public const string Photo = "Photo";
    public const string Letter = "Letter";
    public const string Report = "Report";
    public const string Manual = "Manual";
    public const string Resume = "Resume";
    public const string Bill = "Bill";
    public const string Contract = "Contract";
    public const string Legal = "Legal";
    public const string Medical = "Medical";
    public const string Academic = "Academic";
    public const string Financial = "Financial";
    public const string Personal = "Personal";
    public const string Technical = "Technical";
    public const string Correspondence = "Correspondence";

    public static IReadOnlyList<string> All { get; } =
    [
        Invoice, Receipt, Recipe, Whitepaper, Photo, Letter, Report, Manual,
        Resume, Bill, Contract, Legal, Medical, Academic, Financial, Personal,
        Technical, Correspondence
    ];
}

public enum ProcessingStatus
{
    Detected,
    Detecting,
    TypeIdentified,
    Extracting,
    ContentExtracted,
    Classifying,
    Classified,
    ExtractingStructured,
    StructuredExtracted,
    Storing,
    Completed,
    Failed,
    CompensationFailed
}

public enum TagSource
{
    Ai,
    User,
    System
}

public enum LlmProviderType
{
    Ollama,
    OpenAi,
    LlamaSharp
}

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

/// <summary>
/// Query intent classification for adaptive retrieval (Phase 4).
/// </summary>
public enum QueryIntent
{
    FactualLookup,     // "how much", "what is the total", "who is the provider"
    ListItems,         // "list all invoices", "show me bills from May"
    Summarize,         // "summarize this document", "what is this about"
    Compare,           // "compare bill A and B"
    Calculate,         // "sum all bills from 2023", "average monthly cost"
    Explain,           // "explain the charges", "what does this mean"
    Search,            // "find documents about insurance"
    Conversational     // "hello", "thank you"
}
