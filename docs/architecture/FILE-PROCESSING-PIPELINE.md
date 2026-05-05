# File Sentinel — Persisted Wolverine Saga and Processing Pipeline

**Date:** 2026-04-12

---

## 1. Overview

The current implementation uses a persisted **Wolverine saga** for orchestration and keeps **FileProcessingPipeline** as the step engine that performs the actual document-processing work. `FileWatcherService` publishes `FileDetectedEvent`, step handlers load and persist `FileProcessingSaga`, and the pipeline methods execute Detection, Extraction, Classification, Structured Extraction, Storage, and failure movement. The saga ensures:
- Each step is durable (survives process restarts)
- Failed steps trigger compensation (mark as failed, move to failed folder)
- The file processing status is always trackable

`ProcessFileCommand` remains only as a compatibility entry point for direct pipeline invocation in narrow tests/manual flows; it is no longer the watcher's main runtime path.

---

## 2. Runtime Model

The current runtime is split across three cooperating types:

- `FileProcessingSaga : Wolverine.Saga` is the persisted orchestration state stored in `ApplicationDbContext.SagaStates`.
- `FileProcessingPipeline` contains the existing document-processing algorithm and the stepwise public operations used by the saga handlers.
- `FileProcessingState` is a transient working DTO used by the pipeline, notifications, and UI state updates.

The older generic `Saga<FileProcessingState>` examples are no longer accurate for Wolverine 5.32.0. The authoritative implementation uses a non-generic `Wolverine.Saga` with the saga object itself as the persisted state.

## 3. Persisted Saga State

```csharp
// Features/FileProcessing/Saga/FileProcessingState.cs
namespace FileSentinel.Application.Features.FileProcessing.Saga;

public class FileProcessingState
{
    // Wolverine requires Guid Id for saga correlation
    public Guid Id { get; set; }
    
    // File identity
    public string OriginalFilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string FileHash { get; set; } = "";
    public long FileSizeBytes { get; set; }
    public string MimeType { get; set; } = "";
    
    // Processing state machine
    public FileProcessingStatus Status { get; set; } = FileProcessingStatus.Detected;
    
    // Step outputs (accumulated through saga)
    public FileCategory? DetectedCategory { get; set; }        // PDF, Image, Text, DOCX
    public string? RawExtractedContent { get; set; }           // Text from file
    public DocumentType? ClassifiedType { get; set; }          // Invoice, Receipt, Recipe, etc.
    public float ClassificationConfidence { get; set; }
    public string? SelectedSkillName { get; set; }             // "pdf-invoice-processor"
    public string? StructuredDataJson { get; set; }            // Skill extraction output
    public string? Summary { get; set; }
    public string? PrimaryTag { get; set; }
    public List<string> Tags { get; set; } = [];
    
    // Error tracking
    public string? ErrorMessage { get; set; }
    public int Attempts { get; set; }
    public string? FailedAtStep { get; set; }
    
    // Timing
    public DateTime DetectedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public enum FileProcessingStatus
{
    Detected,
    Detecting,
    TypeIdentified,
    Extracting,
    Extracted,
    Classifying,
    Classified,
    ExtractingStructured,
    StructuredExtracted,
    Storing,
    Completed,
    Failed,
    Compensating
}
```

---

## 4. Commands & Events

```csharp
// ── Events ──

// Triggered by FileSystemWatcher when a new file is detected
public record FileDetectedEvent(
    string FilePath, 
    string FileName, 
    DateTime DetectedAt);

// Emitted after MIME type detection
public record FileTypeIdentifiedEvent(
    Guid SagaId, 
    FileCategory Category, 
    string MimeType);

// Emitted after raw content extraction
public record ExtractionCompletedEvent(
    Guid SagaId, 
    string ExtractedContent, 
    string ExtractorUsed);

// Emitted after document classification
public record ClassificationCompletedEvent(
    Guid SagaId, 
    DocumentType DocumentType, 
    float Confidence, 
    string SuggestedTag,
    string SelectedSkill);

// Emitted after structured data extraction via skill
public record StructuredDataExtractedEvent(
    Guid SagaId, 
    string StructuredDataJson, 
    string Summary, 
    List<string> Tags);

// Emitted after storage in SQL + vector DB
public record FileStoredEvent(
    Guid SagaId, 
    Guid ProcessedFileId);

// Emitted on any step failure
public record FileProcessingFailedEvent(
    Guid SagaId, 
    string Step, 
    string Error);


// ── Commands ──

public record DetectFileTypeCommand(Guid SagaId, string FilePath);
public record ExtractFileContentCommand(Guid SagaId, string FilePath, FileCategory Category);
public record ClassifyDocumentCommand(Guid SagaId, string ExtractedContent, FileCategory Category);
public record ExtractStructuredDataCommand(Guid SagaId, string ExtractedContent, 
    DocumentType DocumentType, string SkillName);
public record StoreProcessedFileCommand(Guid SagaId);

// Compensation
public record MarkFileFailedCommand(Guid SagaId, string Reason);
public record MoveToFailedFolderCommand(Guid SagaId, string FilePath, string Error);
```

---

## 4. The Saga Class

```csharp
// Features/FileProcessing/Saga/FileProcessingSaga.cs
namespace FileSentinel.Application.Features.FileProcessing.Saga;

using Wolverine;
using Wolverine.Persistence.Sagas;

/// <summary>
/// Persists file processing state and emits the next command/event for each step.
/// The heavy document-processing work still lives in FileProcessingPipeline.
/// </summary>
public class FileProcessingSaga : Wolverine.Saga
{
    private readonly ILogger<FileProcessingSaga> _logger;

    public FileProcessingSaga(ILogger<FileProcessingSaga> logger)
    {
        _logger = logger;
    }

    // ─── STEP 1: File detected → Start saga, detect file type ───
    public static (FileProcessingSaga, DetectFileTypeCommand) Start(
        FileDetectedEvent @event,
        ILogger<FileProcessingSaga> logger)
    {
        var state = new FileProcessingSaga
        {
            Id = Guid.NewGuid(),
            FilePath = @event.FilePath,
            FileName = @event.FileName,
            ForceReprocess = @event.ForceReprocess,
            PreferredDocumentType = @event.PreferredDocumentType,
            Status = ProcessingStatus.Detected,
            DetectedAt = @event.DetectedAt,
            StartedAt = DateTime.UtcNow
        };

        logger.LogInformation("Starting file processing saga {SagaId} for {File}", state.Id, state.FileName);

        return (state, new DetectFileTypeCommand(
            state.Id,
            @event.FilePath,
            @event.ForceReprocess,
            @event.PreferredDocumentType));
    }

    // ─── STEP 2: Type identified → Extract raw content ───
    public ExtractFileContentCommand Handle(
        FileTypeIdentifiedEvent @event,
        ILogger<FileProcessingSaga> logger)
    {
        FileCategory = @event.Category;
        MimeType = @event.MimeType;
        FileHash = @event.FileHash;

        logger.LogInformation(
            "File {FileName} identified as {Category}, starting extraction",
            FileName, @event.Category);

        return new ExtractFileContentCommand(Id, FilePath, @event.Category);
    }

    // Current implementation notes:
    // - Explicit reprocess can carry PreferredDocumentType when the user has already corrected
    //   the document type to one that maps to an existing skill.
    // - FileProcessingPipeline reuses that mapped skill during forced reprocess and can skip a
    //   fresh classification pass for that file.
    // - Failed-folder movement is now decided centrally by ShouldMoveToFailedFolder(...), which
    //   returns false when KeepFilesInPlace=true, including saga compensation paths.

    // ─── STEP 3: Content extracted → Classify document type ───
    public ClassifyDocumentCommand Handle(
        ExtractionCompletedEvent @event,
        FileProcessingState state)
    {
        state.RawExtractedContent = @event.ExtractedContent;
        state.Status = FileProcessingStatus.Classifying;

        _logger.LogInformation(
            "Extraction complete for {FileName} ({Length} chars), classifying...",
            state.FileName, @event.ExtractedContent.Length);

        return new ClassifyDocumentCommand(
            state.Id, @event.ExtractedContent, state.DetectedCategory!.Value);
    }

    // ─── STEP 4: Classified → Extract structured data with skill ───
    public ExtractStructuredDataCommand Handle(
        ClassificationCompletedEvent @event,
        FileProcessingState state)
    {
        state.ClassifiedType = @event.DocumentType;
        state.ClassificationConfidence = @event.Confidence;
        state.PrimaryTag = @event.SuggestedTag;
        state.SelectedSkillName = @event.SelectedSkill;
        state.Status = FileProcessingStatus.ExtractingStructured;

        _logger.LogInformation(
            "File {FileName} classified as {Type} (confidence: {Confidence:P0}), " +
            "using skill {Skill}",
            state.FileName, @event.DocumentType, @event.Confidence, @event.SelectedSkill);

        return new ExtractStructuredDataCommand(
            state.Id, state.RawExtractedContent!, 
            @event.DocumentType, @event.SelectedSkill);
    }

    // ─── STEP 5: Structured data extracted → Store everything ───
    public StoreProcessedFileCommand Handle(
        StructuredDataExtractedEvent @event,
        FileProcessingState state)
    {
        state.StructuredDataJson = @event.StructuredDataJson;
        state.Summary = @event.Summary;
        state.Tags = @event.Tags;
        state.Status = FileProcessingStatus.Storing;

        _logger.LogInformation(
            "Structured extraction complete for {FileName}, storing...",
            state.FileName);

        return new StoreProcessedFileCommand(state.Id);
    }

    // ─── STEP 6: Stored → Complete saga ───
    public void Handle(
        FileStoredEvent @event,
        FileProcessingState state)
    {
        state.Status = FileProcessingStatus.Completed;
        state.CompletedAt = DateTime.UtcNow;

        var duration = state.CompletedAt.Value - state.StartedAt!.Value;
        _logger.LogInformation(
            "File {FileName} processed successfully in {Duration:g}. " +
            "Type: {Type}, Tag: {Tag}",
            state.FileName, duration, state.ClassifiedType, state.PrimaryTag);

        // Saga completes — Wolverine removes state
        MarkCompleted();
    }

    // ─── COMPENSATION: Any step failure ───
    public MoveToFailedFolderCommand Handle(
        FileProcessingFailedEvent @event,
        FileProcessingState state)
    {
        state.Status = FileProcessingStatus.Failed;
        state.ErrorMessage = @event.Error;
        state.FailedAtStep = @event.Step;
        state.Attempts++;

        _logger.LogError(
            "File {FileName} failed at step {Step}: {Error}",
            state.FileName, @event.Step, @event.Error);

        MarkCompleted(); // End saga

        return new MoveToFailedFolderCommand(state.OriginalFilePath, @event.Error);
    }
}
```

---

## 5. Step Handlers

### 5.1 File Type Detection

```csharp
// Features/FileDetection/Commands/DetectFileTypeHandler.cs
namespace FileSentinel.Application.Features.FileDetection.Commands;

public class DetectFileTypeHandler
{
    private readonly IFileTypeDetector _detector;
    private readonly ILogger<DetectFileTypeHandler> _logger;

    public DetectFileTypeHandler(IFileTypeDetector detector, ILogger<DetectFileTypeHandler> logger)
    {
        _detector = detector;
        _logger = logger;
    }

    /// <summary>
    /// Detects file type using MIME type + extension + magic bytes.
    /// Emits FileTypeIdentifiedEvent on success, FileProcessingFailedEvent on failure.
    /// </summary>
    public async Task<object> Handle(DetectFileTypeCommand command, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(command.FilePath))
                return new FileProcessingFailedEvent(command.SagaId, "Detection", 
                    $"File not found: {command.FilePath}");

            var result = await _detector.DetectAsync(command.FilePath, ct);
            
            if (result.IsFailed)
                return new FileProcessingFailedEvent(command.SagaId, "Detection", 
                    result.Errors.First().Message);

            return new FileTypeIdentifiedEvent(
                command.SagaId, result.Value.Category, result.Value.MimeType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File type detection failed for {File}", command.FilePath);
            return new FileProcessingFailedEvent(command.SagaId, "Detection", ex.Message);
        }
    }
}
```

### 5.2 File Type Detector Service

```csharp
// Features/FileDetection/Services/FileTypeDetector.cs
namespace FileSentinel.Application.Features.FileDetection.Services;

public class FileTypeDetector : IFileTypeDetector
{
    // Magic bytes for common formats
    private static readonly Dictionary<string, (byte[] Magic, FileCategory Category, string Mime)> _magicBytes = new()
    {
        // PDF: %PDF
        { "PDF", (new byte[] { 0x25, 0x50, 0x44, 0x46 }, FileCategory.Pdf, "application/pdf") },
        // PNG: 137 80 78 71
        { "PNG", (new byte[] { 0x89, 0x50, 0x4E, 0x47 }, FileCategory.Image, "image/png") },
        // JPEG: FF D8 FF
        { "JPEG", (new byte[] { 0xFF, 0xD8, 0xFF }, FileCategory.Image, "image/jpeg") },
        // GIF: GIF8
        { "GIF", (new byte[] { 0x47, 0x49, 0x46, 0x38 }, FileCategory.Image, "image/gif") },
        // DOCX/XLSX (ZIP): PK
        { "ZIP", (new byte[] { 0x50, 0x4B, 0x03, 0x04 }, FileCategory.Document, "application/zip") },
        // WebP: RIFF....WEBP 
        { "WEBP", (new byte[] { 0x52, 0x49, 0x46, 0x46 }, FileCategory.Image, "image/webp") },
    };

    private static readonly Dictionary<string, (FileCategory Category, string Mime)> _extensionMap = new(
        StringComparer.OrdinalIgnoreCase)
    {
        { ".pdf", (FileCategory.Pdf, "application/pdf") },
        { ".png", (FileCategory.Image, "image/png") },
        { ".jpg", (FileCategory.Image, "image/jpeg") },
        { ".jpeg", (FileCategory.Image, "image/jpeg") },
        { ".gif", (FileCategory.Image, "image/gif") },
        { ".bmp", (FileCategory.Image, "image/bmp") },
        { ".webp", (FileCategory.Image, "image/webp") },
        { ".txt", (FileCategory.Text, "text/plain") },
        { ".md", (FileCategory.Text, "text/markdown") },
        { ".csv", (FileCategory.Spreadsheet, "text/csv") },
        { ".docx", (FileCategory.Document, "application/vnd.openxmlformats-officedocument.wordprocessingml.document") },
        { ".doc", (FileCategory.Document, "application/msword") },
        { ".xlsx", (FileCategory.Spreadsheet, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet") },
        { ".eml", (FileCategory.Email, "message/rfc822") },
    };

    public Task<Result<FileTypeResult>> DetectAsync(string filePath, CancellationToken ct)
    {
        var ext = Path.GetExtension(filePath);
        
        // Try magic bytes first (more reliable than extension)
        try
        {
            using var fs = File.OpenRead(filePath);
            var header = new byte[8];
            var bytesRead = fs.Read(header, 0, 8);
            
            foreach (var (name, (magic, category, mime)) in _magicBytes)
            {
                if (bytesRead >= magic.Length && header.AsSpan(0, magic.Length).SequenceEqual(magic))
                {
                    // Special case: ZIP could be DOCX or XLSX
                    if (name == "ZIP")
                    {
                        return Task.FromResult(DetectZipSubtype(filePath, ext));
                    }
                    return Task.FromResult(Result.Ok(new FileTypeResult(category, mime)));
                }
            }
        }
        catch (IOException)
        {
            // Fall through to extension-based detection
        }

        // Fallback to extension
        if (_extensionMap.TryGetValue(ext, out var mapping))
        {
            return Task.FromResult(Result.Ok(new FileTypeResult(mapping.Category, mapping.Mime)));
        }

        return Task.FromResult(Result.Fail<FileTypeResult>(
            $"Unsupported file type: {ext}"));
    }

    private static Result<FileTypeResult> DetectZipSubtype(string filePath, string ext)
    {
        return ext.ToLowerInvariant() switch
        {
            ".docx" => Result.Ok(new FileTypeResult(FileCategory.Document,
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document")),
            ".xlsx" => Result.Ok(new FileTypeResult(FileCategory.Spreadsheet,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")),
            _ => Result.Ok(new FileTypeResult(FileCategory.Document, "application/zip"))
        };
    }
}

public record FileTypeResult(FileCategory Category, string MimeType);
```

### 5.3 Content Extractors

```csharp
// Features/Extraction/Services/PdfExtractor.cs
namespace FileSentinel.Application.Features.Extraction.Services;

using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

public class PdfExtractor : IPdfExtractor
{
    private readonly ILogger<PdfExtractor> _logger;

    public PdfExtractor(ILogger<PdfExtractor> logger) => _logger = logger;

    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            try
            {
                using var document = PdfDocument.Open(filePath);
                var sb = new StringBuilder();

                sb.AppendLine($"[PDF Document: {document.NumberOfPages} pages]");
                sb.AppendLine($"[Title: {document.Information?.Title ?? "Unknown"}]");
                sb.AppendLine($"[Author: {document.Information?.Author ?? "Unknown"}]");
                sb.AppendLine();

                foreach (var page in document.GetPages())
                {
                    sb.AppendLine($"--- Page {page.Number} ---");
                    sb.AppendLine(page.Text);
                    sb.AppendLine();
                }

                var text = sb.ToString();
                _logger.LogInformation("Extracted {Chars} chars from {Pages} pages of {File}",
                    text.Length, document.NumberOfPages, Path.GetFileName(filePath));

                return Result.Ok(text);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "PDF extraction failed for {File}", filePath);
                return Result.Fail<string>($"PDF extraction failed: {ex.Message}");
            }
        }, ct);
    }
}

// Features/Extraction/Services/ImageExtractor.cs
namespace FileSentinel.Application.Features.Extraction.Services;

public class ImageExtractor : IImageExtractor
{
    private readonly ILlmService _llm;
    private readonly ILogger<ImageExtractor> _logger;
    private const int MaxImageDimension = 1024; // Resize for LLM efficiency

    public ImageExtractor(ILlmService llm, ILogger<ImageExtractor> logger)
    {
        _llm = llm;
        _logger = logger;
    }

    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct)
    {
        try
        {
            var imageBytes = await File.ReadAllBytesAsync(filePath, ct);
            var mimeType = GetMimeType(filePath);

            // Resize if needed (saves VRAM and speeds up vision models)
            imageBytes = ResizeIfNeeded(imageBytes, mimeType);

            // Use vision LLM to describe the image
            var description = await _llm.GenerateWithVisionAsync(
                systemPrompt: """
                    You are an image analysis specialist. Describe what you see in detail.
                    If this is a receipt or invoice, extract all text, amounts, dates, and vendor info.
                    If this is a photo, describe people, scene, objects, colors, and mood.
                    If this is a document scan, extract all visible text.
                    Be thorough and precise.
                    """,
                userMessage: "Analyze this image and provide a detailed description of its contents.",
                imageBytes: imageBytes,
                mimeType: mimeType,
                ct: ct);

            return Result.Ok(description);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Image extraction failed for {File}", filePath);
            return Result.Fail<string>($"Image extraction failed: {ex.Message}");
        }
    }

    private byte[] ResizeIfNeeded(byte[] imageBytes, string mimeType)
    {
        // Use SkiaSharp for cross-platform resizing
        using var bitmap = SkiaSharp.SKBitmap.Decode(imageBytes);
        if (bitmap is null || (bitmap.Width <= MaxImageDimension && bitmap.Height <= MaxImageDimension))
            return imageBytes;

        var ratio = Math.Min((float)MaxImageDimension / bitmap.Width, 
                            (float)MaxImageDimension / bitmap.Height);
        var newWidth = (int)(bitmap.Width * ratio);
        var newHeight = (int)(bitmap.Height * ratio);

        using var resized = bitmap.Resize(new SkiaSharp.SKImageInfo(newWidth, newHeight), 
            SkiaSharp.SKFilterQuality.High);
        using var image = SkiaSharp.SKImage.FromBitmap(resized);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        return data.ToArray();
    }

    private static string GetMimeType(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        };
}

// Features/Extraction/Services/TextExtractor.cs
public class TextExtractor : ITextExtractor
{
    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct)
    {
        try
        {
            var text = await File.ReadAllTextAsync(filePath, ct);
            return Result.Ok(text);
        }
        catch (Exception ex)
        {
            return Result.Fail<string>($"Text extraction failed: {ex.Message}");
        }
    }
}

// Features/Extraction/Services/DocxExtractor.cs
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

public class DocxExtractor : IDocxExtractor
{
    public async Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            try
            {
                using var doc = WordprocessingDocument.Open(filePath, false);
                var body = doc.MainDocumentPart?.Document?.Body;
                if (body is null)
                    return Result.Fail<string>("Empty or corrupt DOCX file");

                var sb = new StringBuilder();
                
                foreach (var element in body.Elements())
                {
                    if (element is Paragraph p)
                    {
                        var style = p.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
                        if (style?.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) == true)
                        {
                            sb.AppendLine();
                            sb.AppendLine($"## {p.InnerText}");
                        }
                        else
                        {
                            sb.AppendLine(p.InnerText);
                        }
                    }
                    else if (element is Table table)
                    {
                        sb.AppendLine();
                        foreach (var row in table.Elements<TableRow>())
                        {
                            var cells = row.Elements<TableCell>()
                                .Select(c => c.InnerText);
                            sb.AppendLine("| " + string.Join(" | ", cells) + " |");
                        }
                        sb.AppendLine();
                    }
                }

                return Result.Ok(sb.ToString());
            }
            catch (Exception ex)
            {
                return Result.Fail<string>($"DOCX extraction failed: {ex.Message}");
            }
        }, ct);
    }
}
```

### 5.4 Content Extraction Router

```csharp
// Features/Extraction/Commands/ExtractFileContentHandler.cs
namespace FileSentinel.Application.Features.Extraction.Commands;

public class ExtractFileContentHandler
{
    private readonly IPdfExtractor _pdfExtractor;
    private readonly IImageExtractor _imageExtractor;
    private readonly ITextExtractor _textExtractor;
    private readonly IDocxExtractor _docxExtractor;
    private readonly ILogger<ExtractFileContentHandler> _logger;

    public ExtractFileContentHandler(
        IPdfExtractor pdfExtractor,
        IImageExtractor imageExtractor,
        ITextExtractor textExtractor,
        IDocxExtractor docxExtractor,
        ILogger<ExtractFileContentHandler> logger)
    {
        _pdfExtractor = pdfExtractor;
        _imageExtractor = imageExtractor;
        _textExtractor = textExtractor;
        _docxExtractor = docxExtractor;
        _logger = logger;
    }

    public async Task<object> Handle(ExtractFileContentCommand command, CancellationToken ct)
    {
        _logger.LogInformation("Extracting content from {File} as {Category}",
            command.FilePath, command.Category);

        var result = command.Category switch
        {
            FileCategory.Pdf => await _pdfExtractor.ExtractAsync(command.FilePath, ct),
            FileCategory.Image => await _imageExtractor.ExtractAsync(command.FilePath, ct),
            FileCategory.Text => await _textExtractor.ExtractAsync(command.FilePath, ct),
            FileCategory.Document => await _docxExtractor.ExtractAsync(command.FilePath, ct),
            _ => Result.Fail<string>($"No extractor for category: {command.Category}")
        };

        if (result.IsFailed)
            return new FileProcessingFailedEvent(command.SagaId, "Extraction",
                result.Errors.First().Message);

        return new ExtractionCompletedEvent(
            command.SagaId, result.Value, command.Category.ToString());
    }
}
```

### 5.5 Document Classifier

```csharp
// Features/Classification/Commands/ClassifyDocumentHandler.cs
namespace FileSentinel.Application.Features.Classification.Commands;

public class ClassifyDocumentHandler
{
    private readonly ILlmService _llm;
    private readonly ISkillRegistry _skills;
    private readonly IOptions<WatcherOptions> _watcherOptions;
    private readonly ILogger<ClassifyDocumentHandler> _logger;

    public ClassifyDocumentHandler(
        ILlmService llm, 
        ISkillRegistry skills,
        IOptions<WatcherOptions> watcherOptions,
        ILogger<ClassifyDocumentHandler> logger)
    {
        _llm = llm;
        _skills = skills;
        _watcherOptions = watcherOptions;
        _logger = logger;
    }

    public async Task<object> Handle(ClassifyDocumentCommand command, CancellationToken ct)
    {
        try
        {
            var classifierSkill = _skills.GetInstructions("document-classifier");
            
            // Include expected types from user config
            var expectedTypes = _watcherOptions.Value.ExpectedDocumentTypes.Count > 0
                ? $"\n\nExpected document types: {string.Join(", ", _watcherOptions.Value.ExpectedDocumentTypes)}"
                : "";

            var contentPreview = command.ExtractedContent.Length > 3000
                ? command.ExtractedContent[..3000] + "\n[...truncated...]"
                : command.ExtractedContent;

            var json = await _llm.GenerateJsonAsync(
                systemPrompt: classifierSkill + expectedTypes,
                userMessage: $"File category: {command.Category}\n\nContent:\n{contentPreview}",
                ct: ct);

            var classification = JsonSerializer.Deserialize<ClassificationOutput>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (classification is null)
                return new FileProcessingFailedEvent(command.SagaId, "Classification",
                    "Failed to parse classification JSON");

            // Map document type to the appropriate extraction skill
            var skillName = ResolveSkillName(command.Category, classification.DocumentType);

            return new ClassificationCompletedEvent(
                command.SagaId,
                Enum.Parse<DocumentType>(classification.DocumentType, ignoreCase: true),
                classification.Confidence,
                classification.SuggestedTag,
                skillName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Classification failed");
            return new FileProcessingFailedEvent(command.SagaId, "Classification", ex.Message);
        }
    }

    private string ResolveSkillName(FileCategory category, string documentType)
    {
        return (category, documentType.ToLowerInvariant()) switch
        {
            (FileCategory.Pdf, "invoice" or "receipt") => "pdf-invoice-processor",
            (FileCategory.Pdf, "whitepaper" or "research" or "report") => "pdf-whitepaper-processor",
            (FileCategory.Image, "invoice" or "receipt") => "image-receipt-processor",
            (FileCategory.Image, "photo" or "picture") => "image-cataloger",
            (FileCategory.Text, "recipe") => "text-recipe-processor",
            (FileCategory.Document, _) => "docx-processor",
            _ => "text-general-processor"
        };
    }
}

// Internal model for LLM JSON output
internal record ClassificationOutput(
    string DocumentType,
    float Confidence,
    string SuggestedTag,
    string Reasoning);
```

### 5.6 Structured Data Extraction (Skill-Based)

```csharp
// Features/Extraction/Commands/ExtractStructuredDataHandler.cs  
// (lives under FileProcessing but reuses Extraction feature folder)
namespace FileSentinel.Application.Features.FileProcessing.Commands;

public class ExtractStructuredDataHandler
{
    private readonly ILlmService _llm;
    private readonly ISkillRegistry _skills;
    private readonly ILogger<ExtractStructuredDataHandler> _logger;

    public ExtractStructuredDataHandler(
        ILlmService llm, ISkillRegistry skills,
        ILogger<ExtractStructuredDataHandler> logger)
    {
        _llm = llm;
        _skills = skills;
        _logger = logger;
    }

    public async Task<object> Handle(ExtractStructuredDataCommand command, CancellationToken ct)
    {
        try
        {
            // Load the skill-specific instructions 
            var skillInstructions = _skills.GetInstructions(command.SkillName);

            // Generate structured extraction
            var json = await _llm.GenerateJsonAsync(
                systemPrompt: skillInstructions,
                userMessage: command.ExtractedContent,
                ct: ct);

            // Generate summary (separate call with low token budget)
            var summary = await _llm.GenerateAsync(
                systemPrompt: "Summarize the following document in 2-3 sentences. " +
                    "Focus on key facts: who, what, when, how much.",
                userMessage: command.ExtractedContent,
                temperature: 0.1f,
                ct: ct);

            // Extract tags from the structured data
            var tags = ExtractTags(json, command.DocumentType);

            return new StructuredDataExtractedEvent(
                command.SagaId, json, summary, tags);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Structured extraction failed with skill {Skill}", command.SkillName);
            return new FileProcessingFailedEvent(command.SagaId, "StructuredExtraction", ex.Message);
        }
    }

    private static List<string> ExtractTags(string json, DocumentType docType)
    {
        var tags = new List<string> { docType.ToString().ToLowerInvariant() };
        
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            
            // Extract common fields as tags
            if (root.TryGetProperty("vendor", out var vendor))
                tags.Add(vendor.GetString()!.ToLowerInvariant());
            if (root.TryGetProperty("store", out var store))
                tags.Add(store.GetString()!.ToLowerInvariant());
            if (root.TryGetProperty("cuisine", out var cuisine))
                tags.Add(cuisine.GetString()!.ToLowerInvariant());
            if (root.TryGetProperty("suggestedTags", out var suggested) && 
                suggested.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in suggested.EnumerateArray())
                    tags.Add(tag.GetString()!.ToLowerInvariant());
            }
        }
        catch { /* Non-critical — tags are best-effort */ }

        return tags.Distinct().ToList();
    }
}
```

### 5.7 Storage Handler

```csharp
// Features/Storage/Commands/StoreProcessedFileHandler.cs
namespace FileSentinel.Application.Features.Storage.Commands;

public class StoreProcessedFileHandler
{
    private readonly ApplicationDbContext _db;
    private readonly IVectorStore _vectorStore;
    private readonly IEmbeddingService _embedding;
    private readonly IOptions<WatcherOptions> _watcherOptions;
    private readonly ILogger<StoreProcessedFileHandler> _logger;

    public StoreProcessedFileHandler(
        ApplicationDbContext db,
        IVectorStore vectorStore,
        IEmbeddingService embedding,
        IOptions<WatcherOptions> watcherOptions,
        ILogger<StoreProcessedFileHandler> logger)
    {
        _db = db;
        _vectorStore = vectorStore;
        _embedding = embedding;
        _watcherOptions = watcherOptions;
        _logger = logger;
    }

    public async Task<object> Handle(StoreProcessedFileCommand command, CancellationToken ct)
    {
        try
        {
            // Retrieve saga state (Wolverine provides this)
            var state = await _db.Set<FileProcessingState>()
                .FindAsync([command.SagaId], ct);
            
            if (state is null)
                return new FileProcessingFailedEvent(command.SagaId, "Storage", 
                    "Saga state not found");

            // 1. Create ProcessedFile record
            var processedFile = new ProcessedFile
            {
                Id = Guid.NewGuid(),
                OriginalFileName = state.FileName,
                OriginalFilePath = state.OriginalFilePath,
                FileHash = await ComputeHashAsync(state.OriginalFilePath, ct),
                FileSizeBytes = new FileInfo(state.OriginalFilePath).Length,
                MimeType = state.MimeType,
                FileCategory = state.DetectedCategory!.Value,
                DocumentType = state.ClassifiedType!.Value,
                PrimaryTag = state.PrimaryTag ?? "",
                Summary = state.Summary ?? "",
                FullExtraction = state.RawExtractedContent ?? "",
                StructuredDataJson = state.StructuredDataJson ?? "{}",
                ClassificationConfidence = state.ClassificationConfidence,
                Status = ProcessingStatus.Completed,
                DetectedAt = state.DetectedAt,
                ProcessedAt = DateTime.UtcNow,
                ProcessingDuration = DateTime.UtcNow - state.StartedAt!.Value,
                ExtractionVersion = 1
            };

            // 2. Add tags
            foreach (var tagName in state.Tags)
            {
                processedFile.Tags.Add(new FileTag
                {
                    Id = Guid.NewGuid(),
                    Name = tagName,
                    Category = "auto",
                    IsUserDefined = false,
                    ProcessedFileId = processedFile.Id
                });
            }

            // 3. Generate embeddings
            var summaryEmbedding = await _embedding.GenerateEmbeddingAsync(
                processedFile.Summary, ct);
            processedFile.SummaryEmbedding = EmbeddingToBytes(summaryEmbedding);

            // Full text embedding (truncate if too long for embedding model)
            var fullText = processedFile.FullExtraction.Length > 8000
                ? processedFile.FullExtraction[..8000]
                : processedFile.FullExtraction;
            var fullTextEmbedding = await _embedding.GenerateEmbeddingAsync(fullText, ct);
            processedFile.FullTextEmbedding = EmbeddingToBytes(fullTextEmbedding);

            // 4. Save to SQL
            await _db.ProcessedFiles.AddAsync(processedFile, ct);
            await _db.SaveChangesAsync(ct);

            // 5. Save to vector store
            await _vectorStore.UpsertAsync(new VectorDocument
            {
                Id = processedFile.Id.ToString(),
                Content = processedFile.Summary,
                Embedding = summaryEmbedding,
                Metadata = new Dictionary<string, string>
                {
                    ["fileName"] = processedFile.OriginalFileName,
                    ["documentType"] = processedFile.DocumentType.ToString(),
                    ["primaryTag"] = processedFile.PrimaryTag,
                    ["processedAt"] = processedFile.ProcessedAt?.ToString("o") ?? ""
                }
            }, ct);

            // 6. Move file to processed folder (if configured)
            var destFolder = _watcherOptions.Value.ProcessedFolder;
            if (!string.IsNullOrEmpty(destFolder))
            {
                var destPath = Path.Combine(destFolder, 
                    state.PrimaryTag ?? "uncategorized", state.FileName);
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                File.Move(state.OriginalFilePath, destPath, overwrite: false);
                processedFile.ProcessedFilePath = destPath;
                await _db.SaveChangesAsync(ct);
            }

            _logger.LogInformation(
                "File {File} stored successfully. Id: {Id}, Tag: {Tag}",
                state.FileName, processedFile.Id, processedFile.PrimaryTag);

            return new FileStoredEvent(command.SagaId, processedFile.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Storage failed for saga {SagaId}", command.SagaId);
            return new FileProcessingFailedEvent(command.SagaId, "Storage", ex.Message);
        }
    }

    private static async Task<string> ComputeHashAsync(string filePath, CancellationToken ct)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        await using var stream = File.OpenRead(filePath);
        var hash = await sha256.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash);
    }

    private static byte[] EmbeddingToBytes(float[] embedding)
    {
        var bytes = new byte[embedding.Length * sizeof(float)];
        Buffer.BlockCopy(embedding, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
```

---

## 6. Compensation Handler

```csharp
// Features/FileProcessing/Compensation/MoveToFailedFolderHandler.cs
namespace FileSentinel.Application.Features.FileProcessing.Compensation;

public class MoveToFailedFolderHandler
{
    private readonly IOptions<WatcherOptions> _options;
    private readonly ILogger<MoveToFailedFolderHandler> _logger;

    public MoveToFailedFolderHandler(
        IOptions<WatcherOptions> options, 
        ILogger<MoveToFailedFolderHandler> logger)
    {
        _options = options;
        _logger = logger;
    }

    public void Handle(MoveToFailedFolderCommand command)
    {
        try
        {
            if (!File.Exists(command.FilePath))
            {
                _logger.LogWarning("File already moved or deleted: {File}", command.FilePath);
                return;
            }

            var failedDir = _options.Value.FailedFolder;
            if (string.IsNullOrEmpty(failedDir))
            {
                _logger.LogWarning("No failed folder configured, leaving file in place");
                return;
            }

            Directory.CreateDirectory(failedDir);
            var destPath = Path.Combine(failedDir, Path.GetFileName(command.FilePath));
            
            // Append timestamp to avoid overwrite
            if (File.Exists(destPath))
            {
                var name = Path.GetFileNameWithoutExtension(command.FilePath);
                var ext = Path.GetExtension(command.FilePath);
                destPath = Path.Combine(failedDir, 
                    $"{name}_{DateTime.UtcNow:yyyyMMdd_HHmmss}{ext}");
            }

            File.Move(command.FilePath, destPath);

            // Write error sidecar file
            var errorFile = destPath + ".error.txt";
            File.WriteAllText(errorFile, 
                $"Processing failed at: {DateTime.UtcNow:O}\nReason: {command.Reason}");

            _logger.LogInformation("Moved failed file to {Dest}", destPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move file to failed folder: {File}", command.FilePath);
        }
    }
}
```

---

## 7. File System Watcher Integration

```csharp
// Infrastructure/Services/FileWatcherService.cs
namespace FileSentinel.Infrastructure.Services;

public class FileWatcherService : IFileWatcherService, IDisposable
{
    private readonly IMessageBus _messageBus;
    private readonly IOptions<WatcherOptions> _options;
    private readonly IOptions<ProcessingOptions> _processingOptions;
    private readonly ILogger<FileWatcherService> _logger;
    private FileSystemWatcher? _watcher;
    private readonly ConcurrentDictionary<string, DateTime> _debounceTracker = new();

    public FileWatcherService(
        IMessageBus messageBus,
        IOptions<WatcherOptions> options,
        IOptions<ProcessingOptions> processingOptions,
        ILogger<FileWatcherService> logger)
    {
        _messageBus = messageBus;
        _options = options;
        _processingOptions = processingOptions;
        _logger = logger;
    }

    public void Start()
    {
        var sourceFolder = _options.Value.SourceFolder;
        if (!Directory.Exists(sourceFolder))
        {
            Directory.CreateDirectory(sourceFolder);
            _logger.LogInformation("Created source folder: {Folder}", sourceFolder);
        }

        _watcher = new FileSystemWatcher(sourceFolder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            EnableRaisingEvents = true
        };

        // Add filters for each supported extension
        foreach (var ext in _options.Value.FileExtensions)
        {
            _watcher.Filters.Add($"*{ext}");
        }

        _watcher.Created += OnFileCreated;
        _watcher.Renamed += OnFileRenamed;

        _logger.LogInformation("Watching folder: {Folder} for {Extensions}",
            sourceFolder, string.Join(", ", _options.Value.FileExtensions));
    }

    private async void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        await HandleFileEventAsync(e.FullPath, e.Name ?? "");
    }

    private async void OnFileRenamed(object sender, RenamedEventArgs e)
    {
        await HandleFileEventAsync(e.FullPath, e.Name ?? "");
    }

    private async Task HandleFileEventAsync(string fullPath, string fileName)
    {
        // Ignore patterns
        if (_options.Value.IgnorePatterns.Any(p => 
            fileName.Contains(p.Replace("*", ""), StringComparison.OrdinalIgnoreCase)))
            return;

        // Debounce: wait for file write to complete
        var debounceMs = _processingOptions.Value.DebounceMilliseconds;
        _debounceTracker[fullPath] = DateTime.UtcNow;

        await Task.Delay(debounceMs);

        // Only process if no newer event for this file
        if (_debounceTracker.TryGetValue(fullPath, out var lastEvent) &&
            (DateTime.UtcNow - lastEvent).TotalMilliseconds >= debounceMs - 100)
        {
            _debounceTracker.TryRemove(fullPath, out _);

            // Verify file still exists and isn't locked
            if (!await WaitForFileReady(fullPath))
            {
                _logger.LogWarning("File not ready after debounce: {File}", fileName);
                return;
            }

            _logger.LogInformation("New file detected: {File}", fileName);
            await _messageBus.PublishAsync(new FileDetectedEvent(
                fullPath, fileName, DateTime.UtcNow));
        }
    }

    private static async Task<bool> WaitForFileReady(string path, int maxRetries = 5)
    {
        for (int i = 0; i < maxRetries; i++)
        {
            try
            {
                using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return true;
            }
            catch (IOException)
            {
                await Task.Delay(500 * (i + 1));
            }
        }
        return false;
    }

    public void Stop() => _watcher?.Dispose();
    public void Dispose() => _watcher?.Dispose();
}
```



