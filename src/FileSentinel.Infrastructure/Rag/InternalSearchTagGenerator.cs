using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

/// <summary>
/// Generates internal search metadata tags during document processing (Phase 3).
/// These tags exist solely to improve retrieval — never shown to users.
/// Captures: temporal markers, amount ranges, entity names, cross-language synonyms, content markers.
/// </summary>
public static class InternalSearchTagGenerator
{
    /// <summary>
    /// Generate internal search metadata from a processed file's structured data.
    /// Returns a dictionary of tag categories → tag values, serialized as JSON.
    /// </summary>
    public static string GenerateMetadataJson(ProcessedFile file, string structuredDataJson)
    {
        var meta = new Dictionary<string, List<string>>();

        meta["temporal"] = ExtractTemporalTags(structuredDataJson);
        meta["amount_range"] = ExtractAmountRangeTags(structuredDataJson);
        meta["entities"] = ExtractEntityTags(structuredDataJson);
        meta["synonyms"] = GenerateCrossLanguageSynonyms(file.DocumentType, structuredDataJson);
        meta["content_markers"] = DetectContentMarkers(file, structuredDataJson);

        // Remove empty categories
        var filtered = meta.Where(kv => kv.Value.Count > 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        return JsonSerializer.Serialize(filtered);
    }

    /// <summary>
    /// Flatten all internal tags into a single searchable string for embedding.
    /// </summary>
    public static string FlattenForEmbedding(string internalMetadataJson)
    {
        if (string.IsNullOrWhiteSpace(internalMetadataJson) || internalMetadataJson == "{}")
            return "";

        try
        {
            var meta = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(internalMetadataJson);
            if (meta is null) return "";
            return string.Join(", ", meta.Values.SelectMany(v => v).Distinct());
        }
        catch
        {
            return "";
        }
    }

    private static List<string> ExtractTemporalTags(string json)
    {
        var tags = new List<string>();

        // Look for date-like patterns in JSON values
        var datePatterns = new[]
        {
            @"(\d{4})-(\d{2})-(\d{2})",    // ISO date
            @"(\d{2})/(\d{2})/(\d{4})",     // DD/MM/YYYY
            @"(\d{4})-(\d{2})-\d{2}\s+to\s+(\d{4})-(\d{2})-\d{2}" // Date range
        };

        foreach (var pattern in datePatterns)
        {
            foreach (Match m in Regex.Matches(json, pattern))
            {
                if (TryParseDateComponents(m.Value, out var year, out var month))
                {
                    tags.Add(year.ToString());
                    tags.Add(FormatMonthTag(year, month));
                    tags.Add($"q{(month - 1) / 3 + 1}-{year}");

                    // Season tags
                    var season = month switch
                    {
                        >= 3 and <= 5 => "spring",
                        >= 6 and <= 8 => "summer",
                        >= 9 and <= 11 => "autumn",
                        _ => "winter"
                    };
                    tags.Add($"{season}-{year}");
                }
            }
        }

        // Look for billing_period, date, due_date fields specifically
        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Contains("date", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Contains("period", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = prop.Value.ToString();
                        foreach (Match m in Regex.Matches(val, @"(\d{4})-(\d{2})"))
                        {
                            if (int.TryParse(m.Groups[1].Value, out var y) && int.TryParse(m.Groups[2].Value, out var mo))
                            {
                                tags.Add(FormatMonthTag(y, mo));
                            }
                        }
                    }
                }
            }
        }
        catch { /* ignore JSON parse failures */ }

        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> ExtractAmountRangeTags(string json)
    {
        var tags = new List<string>();

        // Try to extract total_amount
        var amount = ExtractDecimalFromJson(json, "total_amount");
        if (amount is null) amount = ExtractDecimalFromJson(json, "amount");

        if (amount.HasValue)
        {
            var v = amount.Value;
            if (v < 10) tags.Add("under-10");
            else if (v < 50) tags.Add("10-to-50");
            else if (v < 100) tags.Add("50-to-100");
            else if (v < 500) tags.Add("100-to-500");
            else if (v < 1000) tags.Add("500-to-1000");
            else tags.Add("over-1000");

            if (v < 100) tags.Add("low-value");
            else if (v < 500) tags.Add("mid-value");
            else tags.Add("high-value");
        }

        return tags;
    }

    private static List<string> ExtractEntityTags(string json)
    {
        var tags = new List<string>();
        var entityFields = new[]
        {
            "provider_name", "vendor_name", "entity_name", "company_name",
            "customer_name", "buyer_name", "seller_name", "merchant"
        };

        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            if (element.ValueKind != JsonValueKind.Object) return tags;

            foreach (var field in entityFields)
            {
                if (element.TryGetProperty(field, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    var name = val.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        // Full name
                        tags.Add(name.ToLowerInvariant());
                        // First significant word (e.g., "EDP" from "EDP Comercial")
                        var firstWord = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (firstWord is not null && firstWord.Length >= 2)
                            tags.Add(firstWord.ToLowerInvariant());
                    }
                }
            }

            // NIF/Tax IDs
            var nifFields = new[] { "entity_nif_tax_id", "customer_nif_tax_id", "seller_nif_tax_id", "buyer_nif_tax_id" };
            foreach (var field in nifFields)
            {
                if (element.TryGetProperty(field, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    var nif = val.GetString();
                    if (!string.IsNullOrWhiteSpace(nif))
                        tags.Add($"nif-{nif}");
                }
            }
        }
        catch { /* ignore */ }

        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> GenerateCrossLanguageSynonyms(string documentType, string json)
    {
        var tags = new List<string>();

        // Document type synonyms (EN ↔ PT)
        var typeSynonyms = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Bill"] = ["bill", "fatura", "conta", "utility-bill"],
            ["Invoice"] = ["invoice", "fatura-comercial", "nota-fiscal"],
            ["Receipt"] = ["receipt", "recibo", "comprovante"],
            ["Resume"] = ["resume", "cv", "currículo", "curriculum-vitae"],
            ["Contract"] = ["contract", "contrato", "acordo"],
            ["Report"] = ["report", "relatório", "informe"],
            ["Letter"] = ["letter", "carta", "correspondência"],
            ["Financial"] = ["financial", "financeiro", "contabilidade"],
            ["Medical"] = ["medical", "médico", "saúde", "health"],
        };

        if (typeSynonyms.TryGetValue(documentType, out var synonyms))
            tags.AddRange(synonyms);
        else
            tags.Add(documentType.ToLowerInvariant());

        // Service type synonyms
        var serviceType = ExtractStringFromJson(json, "service_type");
        if (serviceType is not null)
        {
            var serviceSynonyms = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["electricity"] = ["electricity", "eletricidade", "luz", "energy", "energia", "electric", "elétrico"],
                ["water"] = ["water", "água", "saneamento"],
                ["gas"] = ["gas", "gás", "gás-natural", "natural-gas"],
                ["internet"] = ["internet", "broadband", "banda-larga", "wifi"],
                ["phone"] = ["phone", "telefone", "telecomunicações", "telecom", "mobile", "telemóvel"],
                ["tv"] = ["tv", "television", "televisão", "cable", "cabo"],
                ["insurance"] = ["insurance", "seguro", "apólice"],
                ["condominium"] = ["condominium", "condomínio", "condo"],
            };

            if (serviceSynonyms.TryGetValue(serviceType, out var svcSynonyms))
                tags.AddRange(svcSynonyms);
            else
                tags.Add(serviceType.ToLowerInvariant());
        }

        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> DetectContentMarkers(ProcessedFile file, string json)
    {
        var markers = new List<string>();

        // Check structured data for content indicators
        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in element.EnumerateObject())
                {
                    if (prop.Name.Contains("amount", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Contains("total", StringComparison.OrdinalIgnoreCase))
                        markers.Add("has-amounts");

                    if (prop.Name.Contains("date", StringComparison.OrdinalIgnoreCase))
                        markers.Add("has-dates");

                    if (prop.Name.Contains("items", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.Array)
                        markers.Add("has-line-items");

                    if (prop.Name.Contains("meter", StringComparison.OrdinalIgnoreCase))
                        markers.Add("has-meter-readings");

                    if (prop.Name.Contains("usage", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Contains("consumption", StringComparison.OrdinalIgnoreCase))
                        markers.Add("has-consumption-data");
                }
            }
        }
        catch { /* ignore */ }

        // File-level markers
        if (file.FullExtraction.Length > 10000) markers.Add("long-document");
        if (file.FullExtraction.Length < 1000) markers.Add("short-document");

        var pageCount = Regex.Matches(file.FullExtraction, @"---\s*Page|Página|Page\s+\d").Count;
        if (pageCount > 3) markers.Add("multi-page");

        return markers.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // --- Helpers ---

    private static bool TryParseDateComponents(string dateStr, out int year, out int month)
    {
        year = 0; month = 0;
        var isoMatch = Regex.Match(dateStr, @"(\d{4})-(\d{2})");
        if (isoMatch.Success)
        {
            year = int.Parse(isoMatch.Groups[1].Value);
            month = int.Parse(isoMatch.Groups[2].Value);
            return month >= 1 && month <= 12 && year >= 1900 && year <= 2100;
        }
        return false;
    }

    private static string FormatMonthTag(int year, int month)
    {
        var monthName = CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month).ToLowerInvariant();
        return $"{monthName}-{year}";
    }

    /// <summary>Extract a decimal amount from common JSON amount fields.</summary>
    public static decimal? ExtractDecimalFromJson(string json, string fieldName)
    {
        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            if (element.ValueKind != JsonValueKind.Object) return null;
            if (!element.TryGetProperty(fieldName, out var val)) return null;

            var text = val.ValueKind == JsonValueKind.Number
                ? val.GetDecimal().ToString(CultureInfo.InvariantCulture)
                : val.GetString();

            if (string.IsNullOrWhiteSpace(text)) return null;

            // Parse amounts like "79.53 €", "€79.53", "$1,500.00"
            var cleaned = Regex.Replace(text, @"[€$£¥₹\s,]", "").Replace(',', '.');
            // Handle European format: "1.500,00" → already handled by replacing , with .
            // But if we have multiple dots: "1.500.00" — keep only last as decimal
            var dotCount = cleaned.Count(c => c == '.');
            if (dotCount > 1)
                cleaned = cleaned[..cleaned.LastIndexOf('.')] .Replace(".", "") + cleaned[cleaned.LastIndexOf('.')..];

            return decimal.TryParse(cleaned, NumberStyles.Any, CultureInfo.InvariantCulture, out var result)
                ? result : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractStringFromJson(string json, string fieldName)
    {
        try
        {
            var element = JsonSerializer.Deserialize<JsonElement>(json);
            if (element.ValueKind != JsonValueKind.Object) return null;
            return element.TryGetProperty(fieldName, out var val) && val.ValueKind == JsonValueKind.String
                ? val.GetString() : null;
        }
        catch { return null; }
    }
}
