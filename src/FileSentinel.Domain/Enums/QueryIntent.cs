namespace FileSentinel.Domain;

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
