using System.Text.Json;
using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

/// <summary>
/// Helper sub-agent that extracts specific data from multiple documents
/// and returns compact, structured results. Reduces context sent to the
/// main chat agent, preventing hallucinations and tool-call overload.
/// Uses the same LLM model to avoid model switching overhead.
/// </summary>
public class DataExtractionAgent
{
    private readonly ILlmService _llm;
    private readonly ILogger<DataExtractionAgent> _logger;

    public DataExtractionAgent(ILlmService llm, ILogger<DataExtractionAgent> logger)
    {
        _llm = llm;
        _logger = logger;
    }

    /// <summary>
    /// Extract specific fields from multiple documents based on user query.
    /// Returns a compact summary instead of raw document content.
    /// </summary>
    public async Task<Result<ExtractionResult>> ExtractFromDocumentsAsync(
        string userQuery,
        IReadOnlyList<ProcessedFile> documents,
        CancellationToken ct = default)
    {
        if (documents.Count == 0)
            return Result.Ok(new ExtractionResult([], "Low", "No documents provided"));

        _logger.LogInformation("DataExtractionAgent processing {Count} documents for query: {Query}",
            documents.Count, userQuery);

        // Build compact input: prefer JSONDATA, fall back to summary
        var docInputs = new List<string>();
        foreach (var doc in documents)
        {
            var entry = BuildCompactDocumentEntry(doc);
            docInputs.Add(entry);
        }

        var systemPrompt = BuildExtractionPrompt(userQuery, documents.Count);
        var userPrompt = string.Join("\n\n", docInputs);

        var result = await _llm.GenerateJsonAsync<ExtractionOutput>(systemPrompt, userPrompt, 0.1f, ct);

        if (result.IsFailed)
        {
            _logger.LogWarning("DataExtractionAgent JSON generation failed, falling back to text extraction");
            // Fallback: try text generation and parse manually
            var textResult = await _llm.GenerateAsync(systemPrompt, userPrompt, 0.1f, ct);
            if (textResult.IsFailed)
                return textResult.ToResult<ExtractionResult>();

            return Result.Ok(new ExtractionResult(
                [new ExtractedItem("combined", textResult.Value, null)],
                "Medium",
                $"Extracted from {documents.Count} documents (text fallback)"));
        }

        var output = result.Value;
        var items = output.Results?.Select(r =>
            new ExtractedItem(r.Document ?? "unknown", FormatExtractedValues(r), r.Notes)).ToList() ?? [];

        var confidence = output.Confidence ?? "Medium";

        _logger.LogInformation("DataExtractionAgent extracted {Count} items with {Confidence} confidence",
            items.Count, confidence);

        return Result.Ok(new ExtractionResult(items, confidence,
            $"Extracted from {documents.Count} documents"));
    }

    /// <summary>
    /// Build a compact representation of a document, preferring structured data.
    /// </summary>
    private static string BuildCompactDocumentEntry(ProcessedFile doc)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[Document: {doc.OriginalFileName}]");
        sb.AppendLine($"Type: {doc.DocumentType}");

        if (!string.IsNullOrWhiteSpace(doc.StructuredDataJson) && doc.StructuredDataJson != "{}")
        {
            sb.AppendLine("JSONDATA:");
            try
            {
                var element = JsonSerializer.Deserialize<JsonElement>(doc.StructuredDataJson);
                sb.AppendLine(JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch
            {
                sb.AppendLine(doc.StructuredDataJson);
            }
        }
        else if (!string.IsNullOrWhiteSpace(doc.Summary))
        {
            sb.AppendLine($"Summary: {doc.Summary}");
        }
        else if (!string.IsNullOrWhiteSpace(doc.FullExtraction))
        {
            // Last resort: truncated full text
            var text = doc.FullExtraction.Length > 2000 ? doc.FullExtraction[..2000] + "..." : doc.FullExtraction;
            sb.AppendLine($"Content: {text}");
        }

        return sb.ToString();
    }

    private static string BuildExtractionPrompt(string userQuery, int docCount)
    {
        return
            $$"""
            You are a data extraction assistant. Your ONLY job is to extract specific values from documents and return structured JSON.

            RULES:
            1. Extract ONLY what is asked for. Do NOT add extra information.
            2. Use JSONDATA as the primary source. Only use other content if JSONDATA is missing.
            3. Be precise with numbers — do not round or estimate.
            4. Include the original field name from the source when possible.
            5. If a value is not found in a document, set it to null.

            USER QUERY: {{userQuery}}
            NUMBER OF DOCUMENTS: {{docCount}}

            Respond with ONLY valid JSON in this format:
            {
              "results": [
                { "document": "filename.pdf", "values": { "field": "value" }, "notes": null }
              ],
              "confidence": "High|Medium|Low",
              "summary": "One-line summary of extracted data"
            }
            """;
    }

    private static string FormatExtractedValues(ExtractionOutputItem item)
    {
        if (item.Values is null) return "";
        try
        {
            return JsonSerializer.Serialize(item.Values, new JsonSerializerOptions { WriteIndented = false });
        }
        catch
        {
            return item.Values.ToString() ?? "";
        }
    }
}

// --- Models ---

public record ExtractionResult(
    IReadOnlyList<ExtractedItem> Items,
    string Confidence,
    string Summary);

public record ExtractedItem(
    string DocumentName,
    string ExtractedData,
    string? Notes);

// JSON deserialization models for LLM output
internal class ExtractionOutput
{
    public List<ExtractionOutputItem>? Results { get; set; }
    public string? Confidence { get; set; }
    public string? Summary { get; set; }
}

internal class ExtractionOutputItem
{
    public string? Document { get; set; }
    public JsonElement? Values { get; set; }
    public string? Notes { get; set; }
}
