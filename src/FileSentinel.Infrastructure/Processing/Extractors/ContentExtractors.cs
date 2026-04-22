using System.Text;
using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Processing.Extractors;

public class TextContentExtractor : IContentExtractor
{
    public FileCategory SupportedCategory => FileCategory.Text;

    public Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            var text = File.ReadAllText(filePath, Encoding.UTF8);
            if (text.Length > 50_000)
                text = text[..50_000] + "\n\n[TRUNCATED - original was " + text.Length + " chars]";
            return Task.FromResult(Result.Ok(text));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result.Fail<string>($"Text extraction failed: {ex.Message}"));
        }
    }
}

public class PdfContentExtractor : IContentExtractor
{
    private readonly ILlmService _llmService;
    private readonly ILogger<PdfContentExtractor> _logger;

    public PdfContentExtractor(ILlmService llmService, ILogger<PdfContentExtractor> logger)
    {
        _llmService = llmService;
        _logger = logger;
    }

    public FileCategory SupportedCategory => FileCategory.Pdf;

    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            var sb = new StringBuilder();
            var pageCount = 0;
            var hasText = false;

            try
            {
                // Extract text from all pages
                using var docReader = Docnet.Core.DocLib.Instance.GetDocReader(filePath,
                    new Docnet.Core.Models.PageDimensions(1080, 1920));

                pageCount = docReader.GetPageCount();

                for (int i = 0; i < pageCount; i++)
                {
                    using var page = docReader.GetPageReader(i);
                    var text = page.GetText();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        hasText = true;
                        sb.AppendLine($"--- Page {i + 1} ---");
                        sb.AppendLine(text);
                        sb.AppendLine();
                    }
                }

                // If pages had very little text, the PDF might be image-based
                // Try to render pages as images and use vision model
                if (!hasText || sb.Length < 50)
                {
                    _logger.LogInformation("PDF {File} appears to be image-based, trying vision extraction", Path.GetFileName(filePath));

                    var visionText = await ExtractPdfWithVisionAsync(filePath, docReader, pageCount, ct);
                    if (!string.IsNullOrWhiteSpace(visionText))
                    {
                        sb.AppendLine("\n--- Vision OCR ---");
                        sb.AppendLine(visionText);
                    }
                }
                else if (hasText && pageCount <= 20)
                {
                    // For text-based PDFs, do a vision pass on the first few pages to capture
                    // embedded images, charts, diagrams, and any content text extraction misses
                    var visionPages = Math.Min(pageCount, 3);
                    var imageContext = await ExtractPdfWithVisionAsync(filePath, docReader, visionPages, ct);
                    if (!string.IsNullOrWhiteSpace(imageContext) && imageContext.Length > 50)
                    {
                        sb.AppendLine("\n--- Visual Content ---");
                        sb.AppendLine(imageContext);
                    }
                }
            }
            catch (Exception docnetEx)
            {
                _logger.LogWarning(docnetEx, "Docnet failed for {File}, attempting fallback extraction", Path.GetFileName(filePath));

                // Fallback: try reading as binary and extracting any text-like content
                var fallbackText = await ExtractPdfFallbackAsync(filePath, ct);
                if (!string.IsNullOrWhiteSpace(fallbackText))
                {
                    sb.AppendLine("--- Fallback Extraction ---");
                    sb.AppendLine(fallbackText);
                }
            }

            var result = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(result))
                result = $"[PDF could not be fully parsed - file: {Path.GetFileName(filePath)}, size: {new FileInfo(filePath).Length / 1024.0:F1} KB]";

            // Clean non-printable characters that may break LLM JSON parsing
            result = CleanPdfText(result);

            _logger.LogInformation("Extracted {Length} chars from {Pages} pages in {File}",
                result.Length, pageCount, Path.GetFileName(filePath));

            return Result.Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PDF extraction failed for {File}", filePath);
            return Result.Fail<string>($"PDF extraction failed: {ex.Message}");
        }
    }

    private async Task<string> ExtractPdfFallbackAsync(string filePath, CancellationToken ct)
    {
        try
        {
            // Try to extract any readable strings from the raw PDF bytes
            var bytes = await File.ReadAllBytesAsync(filePath, ct);
            var sb = new StringBuilder();

            // Extract printable ASCII/UTF8 sequences of reasonable length
            var current = new StringBuilder();
            foreach (var b in bytes)
            {
                if (b >= 32 && b < 127)
                {
                    current.Append((char)b);
                }
                else
                {
                    if (current.Length >= 10) // Only keep sequences of 10+ chars
                    {
                        var str = current.ToString().Trim();
                        // Filter out PDF internal commands
                        if (!str.StartsWith('/') && !str.StartsWith("<<") &&
                            !str.Contains("endobj") && !str.Contains("endstream") &&
                            !str.Contains("xref") && str.Length > 3)
                        {
                            sb.AppendLine(str);
                        }
                    }
                    current.Clear();
                }
            }

            return sb.ToString().Trim();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "PDF fallback extraction failed for {File}", Path.GetFileName(filePath));
            return "";
        }
    }

    private async Task<string> ExtractPdfWithVisionAsync(
        string filePath, Docnet.Core.Readers.IDocReader docReader, int pageCountToScan, CancellationToken ct)
    {
        try
        {
            // Render first few pages as images and send to vision model
            var maxPages = Math.Min(pageCountToScan, 5);
            var sb = new StringBuilder();

            for (int i = 0; i < maxPages; i++)
            {
                try
                {
                    using var page = docReader.GetPageReader(i);
                    var rawBytes = page.GetImage();
                    if (rawBytes is null || rawBytes.Length == 0) continue;

                    var width = page.GetPageWidth();
                    var height = page.GetPageHeight();

                    // Convert raw BGRA to PNG using SkiaSharp
                    var imageBytes = ConvertRawToPng(rawBytes, width, height);
                    if (imageBytes is null) continue;

                    var visionResult = await _llmService.GenerateWithVisionAsync(
                        "You are a document OCR system. Extract ALL text from this PDF page image faithfully and completely. " +
                        "Preserve the document structure (headings, lists, tables) as best as possible.",
                        $"Extract all text from page {i + 1} of this PDF document.",
                        imageBytes, "image/png", 0.1f, ct);

                    if (visionResult.IsSuccess && !string.IsNullOrWhiteSpace(visionResult.Value))
                    {
                        sb.AppendLine($"[Page {i + 1} OCR]");
                        sb.AppendLine(visionResult.Value);
                        sb.AppendLine();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Vision extraction failed for page {Page} of {File}", i + 1, Path.GetFileName(filePath));
                }
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "PDF vision extraction failed for {File}", Path.GetFileName(filePath));
            return "";
        }
    }

    private static byte[]? ConvertRawToPng(byte[] rawBgra, int width, int height)
    {
        try
        {
            if (width <= 0 || height <= 0) return null;

            using var bitmap = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
            var expectedSize = width * height * 4;
            if (rawBgra.Length < expectedSize) return null;

            System.Runtime.InteropServices.Marshal.Copy(rawBgra, 0, bitmap.GetPixels(), Math.Min(rawBgra.Length, expectedSize));

            // Resize if too large
            var maxDim = 1920;
            SkiaSharp.SKBitmap finalBitmap = bitmap;
            bool didResize = false;
            if (width > maxDim || height > maxDim)
            {
                var ratio = Math.Min((float)maxDim / width, (float)maxDim / height);
                var newW = (int)(width * ratio);
                var newH = (int)(height * ratio);
                finalBitmap = bitmap.Resize(new SkiaSharp.SKImageInfo(newW, newH), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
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

    private static string CleanPdfText(string text)
    {
        // Remove null bytes and non-printable control characters (keep newline, tab, CR)
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '\n' || c == '\r' || c == '\t' || !char.IsControl(c))
                sb.Append(c);
        }

        var result = sb.ToString();

        // Remove barcode/encoded data patterns (DataMatrix, QR text, binary-to-text encodings)
        // These are long sequences of uppercase letters without normal word structure
        result = System.Text.RegularExpressions.Regex.Replace(result, @"[A-Z]{30,}", " ");

        // Remove long hex/alphanumeric reference strings 
        result = System.Text.RegularExpressions.Regex.Replace(result, @"\b[A-Z0-9]{40,}\b", " ");

        // Collapse excessive whitespace
        result = System.Text.RegularExpressions.Regex.Replace(result, @"\n{4,}", "\n\n\n");
        result = System.Text.RegularExpressions.Regex.Replace(result, @"[ ]{5,}", "  ");

        return result.Trim();
    }
}

public class DocxContentExtractor : IContentExtractor
{
    private readonly ILlmService _llmService;
    private readonly ILogger<DocxContentExtractor> _logger;

    public DocxContentExtractor(ILlmService llmService, ILogger<DocxContentExtractor> logger)
    {
        _llmService = llmService;
        _logger = logger;
    }

    public FileCategory SupportedCategory => FileCategory.Docx;

    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(filePath, false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null)
                return Result.Fail<string>("DOCX has no body");

            var sb = new StringBuilder();

            // Extract text paragraph by paragraph for proper structure
            foreach (var element in body.ChildElements)
            {
                if (element is DocumentFormat.OpenXml.Wordprocessing.Paragraph para)
                {
                    var paraText = para.InnerText;
                    if (!string.IsNullOrWhiteSpace(paraText))
                        sb.AppendLine(paraText);
                    else
                        sb.AppendLine(); // Preserve blank lines
                }
                else if (element is DocumentFormat.OpenXml.Wordprocessing.Table table)
                {
                    sb.AppendLine("[TABLE]");
                    foreach (var row in table.Elements<DocumentFormat.OpenXml.Wordprocessing.TableRow>())
                    {
                        var cells = row.Elements<DocumentFormat.OpenXml.Wordprocessing.TableCell>()
                            .Select(c => c.InnerText.Trim());
                        sb.AppendLine("| " + string.Join(" | ", cells) + " |");
                    }
                    sb.AppendLine("[/TABLE]");
                    sb.AppendLine();
                }
            }

            // Extract embedded images and describe with vision LLM
            var imageDescriptions = await ExtractDocxImagesAsync(doc, ct);
            if (!string.IsNullOrEmpty(imageDescriptions))
            {
                sb.AppendLine("\n--- Embedded Images ---");
                sb.AppendLine(imageDescriptions);
            }

            var result = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(result))
                result = "[Empty DOCX - no extractable content]";

            _logger.LogInformation("Extracted {Length} chars from {File}", result.Length, Path.GetFileName(filePath));
            return Result.Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "DOCX extraction failed for {File}", filePath);
            return Result.Fail<string>($"DOCX extraction failed: {ex.Message}");
        }
    }

    private async Task<string> ExtractDocxImagesAsync(
        DocumentFormat.OpenXml.Packaging.WordprocessingDocument doc, CancellationToken ct)
    {
        try
        {
            var mainPart = doc.MainDocumentPart;
            if (mainPart is null) return "";

            var sb = new StringBuilder();
            var imageNum = 0;
            var maxImages = 5;

            foreach (var imagePart in mainPart.ImageParts)
            {
                if (imageNum >= maxImages) break;

                try
                {
                    using var stream = imagePart.GetStream();
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms, ct);
                    var imageBytes = ms.ToArray();

                    if (imageBytes.Length < 1000) continue; // Skip tiny images (icons, bullets)

                    imageBytes = ResizeIfNeeded(imageBytes);

                    var contentType = imagePart.ContentType;
                    if (string.IsNullOrEmpty(contentType))
                        contentType = "image/png";

                    var result = await _llmService.GenerateWithVisionAsync(
                        "You are a document analysis system. Describe this embedded image from a document. " +
                        "Extract any text visible in the image.",
                        "Describe this image and extract any text.",
                        imageBytes, contentType, 0.1f, ct);

                    if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.Value))
                    {
                        imageNum++;
                        sb.AppendLine($"[Image {imageNum}]: {result.Value}");
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Failed to extract image from DOCX");
                }
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DOCX image extraction failed");
            return "";
        }
    }

    private static byte[] ResizeIfNeeded(byte[] imageBytes)
    {
        try
        {
            if (imageBytes.Length <= 2 * 1024 * 1024) return imageBytes;

            using var original = SkiaSharp.SKBitmap.Decode(imageBytes);
            if (original is null) return imageBytes;

            var maxDim = 1920;
            if (original.Width <= maxDim && original.Height <= maxDim) return imageBytes;

            var ratio = Math.Min((float)maxDim / original.Width, (float)maxDim / original.Height);
            var newW = (int)(original.Width * ratio);
            var newH = (int)(original.Height * ratio);
            using var resized = original.Resize(new SkiaSharp.SKImageInfo(newW, newH), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            if (resized is null) return imageBytes;

            using var image = SkiaSharp.SKImage.FromBitmap(resized);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
            return data.ToArray();
        }
        catch
        {
            return imageBytes;
        }
    }
}

public class ImageContentExtractor : IContentExtractor
{
    private readonly ILlmService _llmService;
    private readonly ILogger<ImageContentExtractor> _logger;

    public ImageContentExtractor(ILlmService llmService, ILogger<ImageContentExtractor> logger)
    {
        _llmService = llmService;
        _logger = logger;
    }

    public FileCategory SupportedCategory => FileCategory.Image;

    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            var imageBytes = await File.ReadAllBytesAsync(filePath, ct);
            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            imageBytes = ResizeIfNeeded(imageBytes, ext);

            var mimeType = ext switch
            {
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => "image/jpeg"
            };

            var result = await _llmService.GenerateWithVisionAsync(
                "You are a document OCR and analysis system. Your task is to extract visible text from an image.\n" +
                "RULES:\n" +
                "- Extract each piece of text ONCE. Do NOT repeat or loop.\n" +
                "- If the image contains a document (invoice, receipt, letter), extract the text preserving structure.\n" +
                "- If it's a photo, provide a brief description (3-5 sentences) and note any visible text.\n" +
                "- Stop immediately once all visible content has been extracted. Do not pad or fill.\n" +
                "- Maximum output: the text visible in the image, nothing more.",
                "Extract all visible text from this image. Do not repeat any line.",
                imageBytes, mimeType, 0.1f, ct);

            if (result.IsFailed)
            {
                _logger.LogWarning("Vision extraction failed for {File}: {Error}",
                    filePath, result.Errors.First().Message);
            }
            else if (result.Value.Length > 8000)
            {
                // Safety net: if output is excessively long, it likely contains hallucinated repetition
                _logger.LogWarning("Vision output unusually large ({Length} chars) for {File}, may contain repetition",
                    result.Value.Length, Path.GetFileName(filePath));
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Image extraction failed for {File}", filePath);
            return Result.Fail<string>($"Image extraction failed: {ex.Message}");
        }
    }

    private static byte[] ResizeIfNeeded(byte[] imageBytes, string ext)
    {
        try
        {
            if (imageBytes.Length <= 2 * 1024 * 1024) return imageBytes;

            using var original = SkiaSharp.SKBitmap.Decode(imageBytes);
            if (original is null) return imageBytes;

            var maxDim = 1920;
            if (original.Width <= maxDim && original.Height <= maxDim) return imageBytes;

            var ratio = Math.Min((float)maxDim / original.Width, (float)maxDim / original.Height);
            var newW = (int)(original.Width * ratio);
            var newH = (int)(original.Height * ratio);

            using var resized = original.Resize(new SkiaSharp.SKImageInfo(newW, newH), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
            if (resized is null) return imageBytes;

            using var image = SkiaSharp.SKImage.FromBitmap(resized);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
            return data.ToArray();
        }
        catch
        {
            return imageBytes;
        }
    }
}
