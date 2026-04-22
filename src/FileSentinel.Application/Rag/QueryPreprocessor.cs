using FileSentinel.Domain;

namespace FileSentinel.Application.Rag;

/// <summary>
/// Preprocesses user queries before retrieval: noise removal, intent classification,
/// and field hint extraction (Phase 4). Deterministic — no LLM calls.
/// </summary>
public static class QueryPreprocessor
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // English
        "how", "much", "is", "the", "a", "an", "in", "of", "for", "to", "and", "or",
        "what", "which", "where", "when", "who", "can", "you", "tell", "me", "about",
        "please", "thanks", "show", "give", "do", "does", "did", "will", "would",
        "could", "should", "there", "this", "that", "these", "those", "it", "its",
        "be", "been", "being", "have", "has", "had", "was", "were", "are", "am",
        "my", "your", "our", "their", "his", "her",
        // Portuguese
        "quanto", "qual", "como", "onde", "quando", "quem", "por", "para", "com",
        "uma", "um", "uns", "umas", "esse", "essa", "este", "esta", "isso", "isto",
        "seu", "sua", "meu", "minha", "nosso", "nossa", "dele", "dela",
        "foi", "ser", "estar", "ter", "havia", "são", "está"
    };

    /// <summary>
    /// Classify query intent from deterministic keyword patterns.
    /// </summary>
    public static QueryIntent ClassifyIntent(string query)
    {
        var lower = query.ToLowerInvariant();

        // Conversational
        if (lower is "hello" or "hi" or "hey" or "thanks" or "thank you" or "olá" or "obrigado"
            || lower.StartsWith("what can you"))
            return QueryIntent.Conversational;

        // Summarize / Explain
        if (lower.Contains("summarize") || lower.Contains("explain") || lower.Contains("what does")
            || lower.Contains("tell me about") || lower.Contains("content of") || lower.Contains("describe")
            || lower.Contains("resumir") || lower.Contains("explicar") || lower.Contains("descrever"))
            return QueryIntent.Summarize;

        // Compare
        if (lower.Contains("compare") || lower.Contains("difference") || lower.Contains("versus")
            || lower.Contains("comparar") || lower.Contains("diferença"))
            return QueryIntent.Compare;

        // Calculate (multi-doc aggregation)
        if ((lower.Contains("sum") && !lower.Contains("summarize")) || lower.Contains("add up")
            || lower.Contains("average") || lower.Contains("total of all")
            || lower.Contains("somar") || lower.Contains("média"))
            return QueryIntent.Calculate;

        // FactualLookup (single-fact retrieval — "how much", "what is the total", "who")
        if (lower.Contains("how much") || lower.Contains("total") || lower.Contains("amount")
            || lower.Contains("cost") || lower.Contains("price") || lower.Contains("due date")
            || lower.Contains("quando vence") || lower.Contains("valor total")
            || lower.Contains("quanto custa") || lower.Contains("quanto paguei")
            || (lower.Contains("who") && (lower.Contains("provider") || lower.Contains("customer") || lower.Contains("vendor"))))
            return QueryIntent.FactualLookup;

        // ListItems
        if (lower.Contains("how many") || lower.Contains("count") || lower.Contains("list all")
            || lower.Contains("show me") || lower.Contains("find") || lower.Contains("which files")
            || lower.Contains("latest") || lower.Contains("recent") || lower.Contains("oldest")
            || lower.Contains("listar") || lower.Contains("mostrar") || lower.Contains("encontrar"))
            return QueryIntent.ListItems;

        // Search (generic)
        if (lower.Contains("search") || lower.Contains("look for") || lower.Contains("procurar")
            || lower.Contains("buscar"))
            return QueryIntent.Search;

        return QueryIntent.Search; // Default
    }

    /// <summary>
    /// Remove noise words from the query to produce cleaner embeddings.
    /// Keeps domain-significant words.
    /// </summary>
    public static string CleanQueryForEmbedding(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cleaned = words.Where(w => !StopWords.Contains(w.TrimEnd('?', '!', '.', ','))).ToList();

        // Keep at least 2 words — don't over-strip
        return cleaned.Count >= 2
            ? string.Join(" ", cleaned)
            : query;
    }

    /// <summary>
    /// Extract structured field hints from query for direct JSON lookup.
    /// Returns the JSON field names that likely answer the query.
    /// </summary>
    public static IReadOnlyList<string> ExtractFieldHints(string query)
    {
        var lower = query.ToLowerInvariant();
        var hints = new List<string>();

        if (lower.Contains("total") || lower.Contains("how much") || lower.Contains("amount")
            || lower.Contains("valor") || lower.Contains("quanto"))
            hints.Add("total_amount");

        if (lower.Contains("due date") || lower.Contains("when") || lower.Contains("deadline")
            || lower.Contains("vencimento") || lower.Contains("prazo"))
            hints.Add("due_date");

        if (lower.Contains("provider") || lower.Contains("company") || lower.Contains("from")
            || lower.Contains("fornecedor") || lower.Contains("empresa"))
            hints.Add("provider_name");

        if (lower.Contains("customer") || lower.Contains("client") || lower.Contains("nome")
            || lower.Contains("cliente"))
            hints.Add("customer_name");

        if (lower.Contains("period") || lower.Contains("billing") || lower.Contains("período"))
            hints.Add("billing_period");

        if (lower.Contains("usage") || lower.Contains("consumption") || lower.Contains("consumo"))
            hints.Add("usage_amount");

        if (lower.Contains("invoice number") || lower.Contains("número"))
            hints.Add("invoice_number");

        if (lower.Contains("address") || lower.Contains("morada") || lower.Contains("endereço"))
            hints.Add("service_address");

        if (lower.Contains("nif") || lower.Contains("tax id") || lower.Contains("contribuinte"))
        {
            hints.Add("entity_nif_tax_id");
            hints.Add("customer_nif_tax_id");
        }

        return hints;
    }

    /// <summary>
    /// Try to extract a direct answer from structured JSON for simple factual queries.
    /// Returns null if no direct answer can be extracted.
    /// </summary>
    public static string? TryDirectJsonAnswer(string structuredDataJson, IReadOnlyList<string> fieldHints)
    {
        if (string.IsNullOrWhiteSpace(structuredDataJson) || structuredDataJson == "{}" || fieldHints.Count == 0)
            return null;

        try
        {
            var json = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(structuredDataJson);
            if (json.ValueKind != System.Text.Json.JsonValueKind.Object)
                return null;

            var answers = new List<string>();
            foreach (var hint in fieldHints)
            {
                if (json.TryGetProperty(hint, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null)
                    answers.Add($"{hint}: {value}");
            }

            return answers.Count > 0 ? string.Join(", ", answers) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Get adaptive search weights based on query intent (Phase 6).
    /// </summary>
    public static (double SqlWeight, double VectorWeight) GetAdaptiveWeights(QueryIntent intent)
    {
        return intent switch
        {
            QueryIntent.FactualLookup => (0.7, 0.3),
            QueryIntent.Summarize or QueryIntent.Explain => (0.2, 0.8),
            QueryIntent.ListItems => (0.8, 0.2),
            QueryIntent.Calculate => (0.6, 0.4),
            QueryIntent.Compare => (0.3, 0.7),
            QueryIntent.Conversational => (0.5, 0.5),
            _ => (0.4, 0.6) // Search default
        };
    }
}
