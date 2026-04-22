using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

/// <summary>
/// Heuristic re-ranker that scores retrieved documents against the query
/// without requiring an additional model (Phase 5).
/// Applied after RRF merge but before context building.
/// </summary>
public static class HeuristicReRanker
{
    /// <summary>
    /// Re-rank a set of candidate files using heuristic signals.
    /// Returns files sorted by adjusted score.
    /// </summary>
    public static List<(ProcessedFile File, double Score)> ReRank(
        string query, QueryIntent intent, List<(ProcessedFile File, double BaseScore)> candidates)
    {
        if (candidates.Count == 0) return [];

        var queryTerms = ExtractKeyTerms(query);

        return candidates
            .Select(c =>
            {
                var score = c.BaseScore;

                // Boost 1: Term matches in structured data (strong signal for factual queries)
                var structuredMatches = CountTermMatches(queryTerms, c.File.StructuredDataJson);
                score += structuredMatches * 0.12;

                // Boost 2: Term matches in summary
                var summaryMatches = CountTermMatches(queryTerms, c.File.Summary);
                score += summaryMatches * 0.08;

                // Boost 3: Document type alignment with intent
                score *= GetDocTypeBoost(c.File.DocumentType, intent);

                // Boost 4: Tag match
                var tagNames = c.File.Tags.Select(t => t.Name).ToList();
                if (queryTerms.Any(t => tagNames.Contains(t, StringComparer.OrdinalIgnoreCase)))
                    score *= 1.15;

                // Boost 5: Internal search metadata matches (Phase 3)
                if (!string.IsNullOrEmpty(c.File.InternalSearchMetadataJson) && c.File.InternalSearchMetadataJson != "{}")
                {
                    var metaMatches = CountTermMatches(queryTerms, c.File.InternalSearchMetadataJson);
                    score += metaMatches * 0.10;
                }

                // Penalty: Low confidence classifications
                if (c.File.ClassificationConfidence < 0.6)
                    score *= 0.85;

                // Recency boost for time-sensitive queries
                if (IsTimeSensitiveQuery(query) && c.File.ProcessedAt.HasValue)
                {
                    var daysSinceProcessed = (DateTime.UtcNow - c.File.ProcessedAt.Value).TotalDays;
                    if (daysSinceProcessed < 7) score *= 1.1;
                    else if (daysSinceProcessed < 30) score *= 1.05;
                }

                return (c.File, Score: score);
            })
            .OrderByDescending(r => r.Score)
            .ToList();
    }

    private static List<string> ExtractKeyTerms(string query)
    {
        return query. Split([' ', ',', '.', '?', '!', ';', ':', '"', '\''],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int CountTermMatches(List<string> terms, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return terms.Count(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    private static double GetDocTypeBoost(string docType, QueryIntent intent)
    {
        return intent switch
        {
            QueryIntent.FactualLookup when docType is "Bill" or "Invoice" or "Receipt" => 1.2,
            QueryIntent.Calculate when docType is "Bill" or "Invoice" or "Financial" => 1.2,
            QueryIntent.Summarize when docType is "Report" or "Contract" or "Whitepaper" => 1.15,
            QueryIntent.ListItems => 1.0, // No doc type preference for listing
            _ => 1.0
        };
    }

    private static bool IsTimeSensitiveQuery(string query)
    {
        var lower = query.ToLowerInvariant();
        return lower.Contains("recent") || lower.Contains("latest") || lower.Contains("last")
            || lower.Contains("today") || lower.Contains("this month") || lower.Contains("this week")
            || lower.Contains("recente") || lower.Contains("último") || lower.Contains("hoje");
    }
}
