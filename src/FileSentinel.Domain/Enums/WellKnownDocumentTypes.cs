namespace FileSentinel.Domain;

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
