using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;

namespace FileSentinel.Infrastructure.Processing;

public class SmartChunkingService
{
    private readonly ILlmService _llm;
    private readonly ILogger<SmartChunkingService> _logger;

    private const int SmallDocumentThreshold = 4000;
    private const int MaxChunkSize = 6000;

    public SmartChunkingService(ILlmService llm, ILogger<SmartChunkingService> logger)
    {
        _llm = llm;
        _logger = logger;
    }

    /// <summary>
    /// Splits document text into semantically meaningful chunks.
    /// Small documents (&lt;4000 chars) are returned as a single chunk.
    /// Larger documents use LLM to identify semantic boundaries.
    /// </summary>
    public async Task<List<string>> ChunkAsync(string text, string fileName, string documentType, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        if (text.Length <= SmallDocumentThreshold)
            return [text];

        try
        {
            var boundaries = await IdentifyBoundariesAsync(text, fileName, documentType, ct);
            if (boundaries.IsSuccess && boundaries.Value.Count > 0)
                return SplitAtBoundaries(text, boundaries.Value);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LLM chunking failed for {File}, using structural fallback", fileName);
        }

        return StructuralChunk(text);
    }

    private async Task<Result<List<int>>> IdentifyBoundariesAsync(string text, string fileName, string documentType, CancellationToken ct)
    {
        // Send only first portion for boundary detection to save tokens
        var preview = text.Length > 12000 ? text[..12000] : text;
        var lineCount = preview.Split('\n').Length;

        var systemPrompt = """
            You are a document analysis system. Given a document's text, identify the line numbers
            where major semantic sections begin. These are natural break points where the topic,
            subject, or purpose of the content changes significantly.
            
            Examples of good break points:
            - Between different chapters or sections
            - Between a cover letter and the resume body
            - Between different invoice line item groups
            - Between the introduction and methodology in a paper
            - Between different topics in meeting notes
            
            Respond with ONLY a JSON array of line numbers (1-indexed) where new sections begin.
            Include line 1 as the first boundary.
            Example: [1, 15, 42, 78, 120]
            """;

        var userPrompt = $"Document: {fileName} (Type: {documentType}, {lineCount} lines)\n\n{preview}";

        var result = await _llm.GenerateJsonAsync<List<int>>(systemPrompt, userPrompt, 0.1f, ct);
        return result;
    }

    private static List<string> SplitAtBoundaries(string text, List<int> lineNumbers)
    {
        var lines = text.Split('\n');
        var chunks = new List<string>();
        var sortedBoundaries = lineNumbers.Where(n => n >= 1 && n <= lines.Length).OrderBy(n => n).Distinct().ToList();

        if (sortedBoundaries.Count == 0 || sortedBoundaries[0] != 1)
            sortedBoundaries.Insert(0, 1);

        for (int i = 0; i < sortedBoundaries.Count; i++)
        {
            var start = sortedBoundaries[i] - 1; // Convert to 0-indexed
            var end = i + 1 < sortedBoundaries.Count ? sortedBoundaries[i + 1] - 1 : lines.Length;

            var chunk = string.Join("\n", lines[start..end]).Trim();
            if (string.IsNullOrWhiteSpace(chunk)) continue;

            // If chunk is still too large, split it further with structural chunking
            if (chunk.Length > MaxChunkSize)
            {
                chunks.AddRange(StructuralChunkInternal(chunk));
            }
            else
            {
                chunks.Add(chunk);
            }
        }

        return chunks.Count > 0 ? chunks : [text.Length > MaxChunkSize ? text[..MaxChunkSize] : text];
    }

    /// <summary>
    /// Fallback chunking that splits on paragraph boundaries.
    /// </summary>
    private static List<string> StructuralChunk(string text)
    {
        return StructuralChunkInternal(text);
    }

    private static List<string> StructuralChunkInternal(string text)
    {
        var chunks = new List<string>();
        var paragraphs = text.Split(["\n\n", "\r\n\r\n"], StringSplitOptions.RemoveEmptyEntries);

        var currentChunk = "";
        foreach (var para in paragraphs)
        {
            if (currentChunk.Length + para.Length + 2 > MaxChunkSize && currentChunk.Length > 0)
            {
                chunks.Add(currentChunk.Trim());
                currentChunk = "";
            }
            currentChunk += para + "\n\n";
        }

        if (!string.IsNullOrWhiteSpace(currentChunk))
            chunks.Add(currentChunk.Trim());

        return chunks.Count > 0 ? chunks : [text.Length > MaxChunkSize ? text[..MaxChunkSize] : text];
    }
}
