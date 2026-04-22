using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Rag;

/// <summary>
/// Extracts Q&A pairs from PDF pages using the vision model (Phase 7.2 enhancement).
/// Renders each page as an image, sends to vision LLM with structured JSON prompt,
/// and returns individually embeddable Q&A pairs with cross-page merging support.
/// </summary>
public class VisionQAExtractor
{
    private readonly ILlmService _llm;
    private readonly ILogger<VisionQAExtractor> _logger;

    private const int MaxPagesPerDocument = 30;

    public VisionQAExtractor(ILlmService llm, ILogger<VisionQAExtractor> logger)
    {
        _llm = llm;
        _logger = logger;
    }

    /// <summary>
    /// Extract Q&A pairs from a PDF file using vision model on each page.
    /// Returns merged, deduplicated pairs ready for embedding.
    /// </summary>
    public async Task<Result<List<ExtractedQAPair>>> ExtractFromPdfAsync(
        string filePath, CancellationToken ct = default)
    {
        try
        {
            using var docReader = Docnet.Core.DocLib.Instance.GetDocReader(filePath,
                new Docnet.Core.Models.PageDimensions(1080, 1920));

            var pageCount = Math.Min(docReader.GetPageCount(), MaxPagesPerDocument);
            _logger.LogInformation("VisionQAExtractor processing {Pages} pages from {File}",
                pageCount, Path.GetFileName(filePath));

            // Pre-extract text from all pages for N+1 overlap context
            var pageTexts = new string[pageCount];
            for (int i = 0; i < pageCount; i++)
            {
                try
                {
                    using var page = docReader.GetPageReader(i);
                    pageTexts[i] = page.GetText() ?? "";
                }
                catch
                {
                    pageTexts[i] = "";
                }
            }

            var allPairs = new List<ExtractedQAPair>();
            var emptyPages = 0;
            var failedPages = 0;

            for (int i = 0; i < pageCount; i++)
            {
                ct.ThrowIfCancellationRequested();

                try
                {
                    // Render page as image
                    using var page = docReader.GetPageReader(i);
                    var rawBytes = page.GetImage();
                    if (rawBytes is null || rawBytes.Length == 0)
                    {
                        _logger.LogDebug("Page {Page}: no image data, skipping", i + 1);
                        continue;
                    }

                    var width = page.GetPageWidth();
                    var height = page.GetPageHeight();
                    var imageBytes = ConvertRawToPng(rawBytes, width, height);
                    if (imageBytes is null)
                    {
                        _logger.LogDebug("Page {Page}: image conversion failed, skipping", i + 1);
                        continue;
                    }

                    // N+1 overlap: get first ~200 chars of next page for context
                    var nextPagePreview = i + 1 < pageCount
                        ? pageTexts[i + 1][..Math.Min(200, pageTexts[i + 1].Length)]
                        : "";

                    // Send to vision model with structured extraction prompt
                    var result = await ExtractPageQAPairsAsync(imageBytes, i + 1, nextPagePreview, ct);

                    if (result?.Pairs is null or { Count: 0 })
                    {
                        if (result is null)
                        {
                            failedPages++;
                            _logger.LogWarning("Page {Page}: extraction failed or returned invalid JSON", i + 1);
                        }
                        else
                        {
                            emptyPages++;
                            _logger.LogDebug("Page {Page}: no Q&A pairs found", i + 1);
                        }
                        continue;
                    }

                    // Add pairs with page and index metadata
                    for (int idx = 0; idx < result.Pairs.Count; idx++)
                    {
                        var pair = result.Pairs[idx];
                        allPairs.Add(new ExtractedQAPair
                        {
                            Question = pair.Question?.Trim() ?? "",
                            Answer = pair.Answer?.Trim() ?? "",
                            Continues = pair.Continues,
                            Page = i + 1,
                            PairIndex = idx
                        });
                    }

                    _logger.LogInformation("Page {Page}: extracted {Count} pairs", i + 1, result.Pairs.Count);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedPages++;
                    _logger.LogWarning(ex, "Page {Page}: extraction error", i + 1);
                }
            }

            // Cross-page merging: stitch answers that span page boundaries
            MergeCrossPageAnswers(allPairs);

            // Remove empty pairs
            allPairs.RemoveAll(p => string.IsNullOrWhiteSpace(p.Question));

            _logger.LogInformation(
                "VisionQAExtractor completed: {Total} pairs from {Pages} pages ({Empty} empty, {Failed} failed) in {File}",
                allPairs.Count, pageCount, emptyPages, failedPages, Path.GetFileName(filePath));

            return Result.Ok(allPairs);
        }
        catch (OperationCanceledException)
        {
            return Result.Fail<List<ExtractedQAPair>>("Extraction cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "VisionQAExtractor failed for {File}", Path.GetFileName(filePath));
            return Result.Fail<List<ExtractedQAPair>>($"Vision Q&A extraction failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Extract Q&A pairs from a single page image via vision model.
    /// </summary>
    private async Task<PageExtractionResult?> ExtractPageQAPairsAsync(
        byte[] imageBytes, int pageNumber, string nextPagePreview, CancellationToken ct)
    {
        var systemPrompt =
            "You are a document extraction assistant.\n" +
            "When given a page image from a PDF, extract all question and answer pairs found in tables.\n" +
            "Return ONLY valid JSON. No explanation, no markdown, no extra text.";

        var userPrompt = new StringBuilder();
        userPrompt.AppendLine("Extract all question and answer pairs from this page.");
        userPrompt.AppendLine();
        userPrompt.AppendLine("If an answer is visibly cut off or incomplete, set \"continues\": true.");
        userPrompt.AppendLine();
        userPrompt.AppendLine("Use this exact format:");
        userPrompt.AppendLine("{");
        userPrompt.AppendLine($"  \"page\": {pageNumber},");
        userPrompt.AppendLine("  \"pairs\": [");
        userPrompt.AppendLine("    { \"question\": \"<question>\", \"answer\": \"<answer>\", \"continues\": false },");
        userPrompt.AppendLine("  ]");
        userPrompt.AppendLine("}");
        userPrompt.AppendLine();
        userPrompt.AppendLine($"If there are no pairs on this page return: {{ \"page\": {pageNumber}, \"pairs\": [] }}");

        if (!string.IsNullOrWhiteSpace(nextPagePreview))
        {
            userPrompt.AppendLine();
            userPrompt.AppendLine("--- PAGE CONTEXT ---");
            userPrompt.AppendLine($"Current page: {pageNumber}");
            userPrompt.AppendLine("Start of next page (for completing truncated answers):");
            userPrompt.AppendLine(nextPagePreview);
        }

        var response = await _llm.GenerateWithVisionAsync(
            systemPrompt, userPrompt.ToString(), imageBytes,
            "image/png", 0.1f, ct);

        if (response.IsFailed)
        {
            _logger.LogWarning("Vision API failed for page {Page}: {Error}",
                pageNumber, response.Errors.FirstOrDefault()?.Message);
            return null;
        }

        return TryParsePageResult(response.Value, pageNumber);
    }

    /// <summary>
    /// Parse the JSON response from the vision model, handling common formatting issues.
    /// </summary>
    private PageExtractionResult? TryParsePageResult(string json, int pageNumber)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        // Strip markdown code fences if present (common with small models)
        json = json.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            json = json[7..];
        else if (json.StartsWith("```"))
            json = json[3..];
        if (json.EndsWith("```"))
            json = json[..^3];
        json = json.Trim();

        // Strip think tags if present
        json = System.Text.RegularExpressions.Regex.Replace(
            json, @"<think>[\s\S]*?</think>", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        try
        {
            var result = JsonSerializer.Deserialize<PageExtractionResult>(json, _jsonOptions);
            if (result is not null)
            {
                result.Pairs ??= [];
                return result;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("Page {Page}: JSON parse failed — {Error}. Raw: {Raw}",
                pageNumber, ex.Message, json.Length > 500 ? json[..500] : json);
        }

        return null;
    }

    /// <summary>
    /// Merge Q&A pairs that span page boundaries.
    /// When a pair has continues=true, append the next pair's answer to it.
    /// </summary>
    internal static void MergeCrossPageAnswers(List<ExtractedQAPair> allPairs)
    {
        for (int i = allPairs.Count - 2; i >= 0; i--)
        {
            if (!allPairs[i].Continues || i + 1 >= allPairs.Count) continue;

            var next = allPairs[i + 1];

            // The next "pair" might be a continuation (answer-only, question is empty or partial)
            // or it might be a new Q&A pair where the first one's answer was just truncated
            if (string.IsNullOrWhiteSpace(next.Question) || next.Page == allPairs[i].Page + 1)
            {
                allPairs[i] = allPairs[i] with
                {
                    Answer = allPairs[i].Answer + " " + next.Answer,
                    Continues = false
                };

                // Only remove the next pair if it was truly a continuation (no own question)
                if (string.IsNullOrWhiteSpace(next.Question))
                {
                    allPairs.RemoveAt(i + 1);
                }
                else
                {
                    // Next pair has its own question — just extend this answer, don't remove
                    allPairs[i] = allPairs[i] with { Continues = false };
                }
            }
        }
    }

    /// <summary>
    /// Create DocumentChunk entries from extracted Q&A pairs for embedding.
    /// Each Q&A pair becomes an independently searchable chunk.
    /// </summary>
    public static List<DocumentChunk> CreateQAChunks(
        ProcessedFile file, List<ExtractedQAPair> pairs, Guid overviewChunkId, int startIndex)
    {
        var chunks = new List<DocumentChunk>();
        var idx = startIndex;

        foreach (var pair in pairs)
        {
            if (string.IsNullOrWhiteSpace(pair.Question)) continue;

            // Embed question + answer together for best recall
            var qaContent = $"Question: {pair.Question}\nAnswer: {pair.Answer}";

            var metadata = JsonSerializer.Serialize(new
            {
                question = pair.Question,
                answer = pair.Answer,
                page = pair.Page,
                pairIndex = pair.PairIndex,
                extractionMethod = "vision"
            });

            chunks.Add(new DocumentChunk
            {
                ParentFileId = file.Id,
                ParentChunkId = overviewChunkId,
                ChunkIndex = idx++,
                ChunkType = ChunkType.QAPair,
                Content = qaContent,
                MetadataJson = metadata,
                TokenEstimate = qaContent.Length / 4,
                IsEmbedded = true
            });
        }

        return chunks;
    }

    private static byte[]? ConvertRawToPng(byte[] rawBgra, int width, int height)
    {
        try
        {
            if (width <= 0 || height <= 0) return null;

            using var bitmap = new SkiaSharp.SKBitmap(width, height,
                SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            var expectedSize = width * height * 4;
            if (rawBgra.Length < expectedSize) return null;

            System.Runtime.InteropServices.Marshal.Copy(rawBgra, 0, bitmap.GetPixels(),
                Math.Min(rawBgra.Length, expectedSize));

            // Resize if too large (save VRAM for vision model)
            var maxDim = 1920;
            SkiaSharp.SKBitmap finalBitmap = bitmap;
            bool didResize = false;
            if (width > maxDim || height > maxDim)
            {
                var ratio = Math.Min((float)maxDim / width, (float)maxDim / height);
                var newW = (int)(width * ratio);
                var newH = (int)(height * ratio);
                finalBitmap = bitmap.Resize(
                    new SkiaSharp.SKImageInfo(newW, newH),
                    new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
                didResize = true;
            }

            using var image = SkiaSharp.SKImage.FromBitmap(finalBitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
            if (didResize) finalBitmap?.Dispose();
            return data.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };
}

// --- Models ---

/// <summary>
/// A single Q&A pair extracted from a PDF page via vision model.
/// </summary>
public record ExtractedQAPair
{
    public string Question { get; init; } = "";
    public string Answer { get; init; } = "";
    public bool Continues { get; init; }
    public int Page { get; init; }
    public int PairIndex { get; init; }
}

/// <summary>
/// Deserialization model for per-page vision model JSON output.
/// </summary>
internal class PageExtractionResult
{
    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("pairs")]
    public List<PageQAPair>? Pairs { get; set; }
}

internal class PageQAPair
{
    [JsonPropertyName("question")]
    public string? Question { get; set; }

    [JsonPropertyName("answer")]
    public string? Answer { get; set; }

    [JsonPropertyName("continues")]
    public bool Continues { get; set; }
}
