using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Processing;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Rag;
using FileSentinel.Infrastructure.Skills;
using Microsoft.Extensions.Options;
using SkiaSharp;

namespace FileSentinel.Infrastructure.Processing;

/// <summary>
/// Collects pipeline processing metrics for the dashboard.
/// Thread-safe singleton that survives across processing runs.
/// </summary>
public class PipelineMetrics
{
    private readonly object _lock = new();
    private readonly List<PipelineRunMetric> _recentRuns = [];
    private int _totalSuccess;
    private int _totalFailed;

    public void Record(PipelineRunMetric metric)
    {
        lock (_lock)
        {
            if (metric.Success) _totalSuccess++; else _totalFailed++;
            _recentRuns.Add(metric);
            // Keep last 200 runs
            if (_recentRuns.Count > 200)
                _recentRuns.RemoveRange(0, _recentRuns.Count - 200);
        }
    }

    public PipelineMetricsSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            var runs = _recentRuns.ToList();
            var successful = runs.Where(r => r.Success).ToList();
            var avgDuration = successful.Count > 0
                ? TimeSpan.FromMilliseconds(successful.Average(r => r.TotalDuration.TotalMilliseconds))
                : TimeSpan.Zero;

            var stepAverages = successful
                .SelectMany(r => r.StepTimings)
                .GroupBy(kv => kv.Key)
                .ToDictionary(
                    g => g.Key,
                    g => TimeSpan.FromMilliseconds(g.Average(kv => kv.Value.TotalMilliseconds)));

            var typeDistribution = runs
                .Where(r => !string.IsNullOrEmpty(r.DocumentType))
                .GroupBy(r => r.DocumentType)
                .ToDictionary(g => g.Key, g => g.Count());

            return new PipelineMetricsSnapshot(
                TotalProcessed: _totalSuccess + _totalFailed,
                TotalSuccess: _totalSuccess,
                TotalFailed: _totalFailed,
                AverageDuration: avgDuration,
                StepAverages: stepAverages,
                TypeDistribution: typeDistribution,
                RecentRuns: runs.TakeLast(20).Reverse().ToList());
        }
    }
}

public record PipelineRunMetric(
    string FileName,
    string DocumentType,
    bool Success,
    TimeSpan TotalDuration,
    Dictionary<string, TimeSpan> StepTimings,
    DateTime CompletedAt);

public record PipelineMetricsSnapshot(
    int TotalProcessed,
    int TotalSuccess,
    int TotalFailed,
    TimeSpan AverageDuration,
    Dictionary<string, TimeSpan> StepAverages,
    Dictionary<string, int> TypeDistribution,
    List<PipelineRunMetric> RecentRuns);

/// <summary>
/// Core file-processing engine reused by the persisted Wolverine saga step handlers.
/// It still supports direct invocation for narrow tests and compatibility entry points.
/// </summary>
public class FileProcessingPipeline
{
    private const string DocumentClassifierSkillName = "document-classifier";
    private static readonly HashSet<string> ImageClassificationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp"
    };
    private static readonly string[] BillingClassificationAnchors =
    [
        "bill", "invoice", "fatura", "account", "total", "amount", "due", "consumption", "consumo",
        "provider", "electricity", "water", "gas", "internet", "phone", "tv", "kw", "kwh", "€", "$"
    ];
    private static readonly string[] TechnicalClassificationAnchors =
    [
        "cap", "mof", "mocq", "moma", "mom", "mot", "estrutura", "project", "projeto",
        "labor", "labour", "hours", "horas", "work", "manual_labor"
    ];
    private static readonly string[] GenericDocumentClassificationAnchors =
    [
        "contract", "resume", "curriculum", "report", "declaration", "manual", "recipe", "faq",
        "question", "answer", "receipt", "merchant", "invoice#", "invoice number"
    ];

    private readonly IFileTypeDetector _detector;
    private readonly IEnumerable<IContentExtractor> _extractors;
    private readonly ILlmService _llm;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectorStore;
    private readonly ISkillRegistry _skillRegistry;
    private readonly IProcessedFileRepository _repository;
    private readonly SmartChunkingService _chunking;
    private readonly VisionQAExtractor _visionQAExtractor;
    private readonly WatcherOptions _watcherOptions;
    private readonly WatcherRuntimeState _watcherRuntimeState;
    private readonly ProcessingOptions _processingOptions;
    private readonly PipelineMetrics _metrics;
    private readonly ILogger<FileProcessingPipeline> _logger;
    private readonly FileProcessingNotifications? _notifications;

    public FileProcessingPipeline(
        IFileTypeDetector detector,
        IEnumerable<IContentExtractor> extractors,
        ILlmService llm,
        IEmbeddingService embedding,
        IVectorStore vectorStore,
        ISkillRegistry skillRegistry,
        IProcessedFileRepository repository,
        SmartChunkingService chunking,
        VisionQAExtractor visionQAExtractor,
        IOptions<WatcherOptions> watcherOptions,
        WatcherRuntimeState watcherRuntimeState,
        IOptions<ProcessingOptions> processingOptions,
        PipelineMetrics metrics,
        ILogger<FileProcessingPipeline> logger,
        FileProcessingNotifications? notifications = null)
    {
        _detector = detector;
        _extractors = extractors;
        _llm = llm;
        _embedding = embedding;
        _vectorStore = vectorStore;
        _skillRegistry = skillRegistry;
        _repository = repository;
        _chunking = chunking;
        _visionQAExtractor = visionQAExtractor;
        _watcherOptions = watcherOptions.Value;
        _watcherRuntimeState = watcherRuntimeState;
        _processingOptions = processingOptions.Value;
        _metrics = metrics;
        _logger = logger;
        _notifications = notifications;
    }

    public event Action<FileProcessingState>? OnStateChanged;

    public async Task<Result<ProcessedFile>> Handle(FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand command, CancellationToken ct)
        => await ProcessFileAsync(command.FilePath, command.ForceReprocess, ct);

    public async Task<Result<ProcessedFile>> ProcessFileAsync(string filePath, bool forceReprocess, CancellationToken ct = default)
    {
        var state = new FileProcessingState { FilePath = filePath };
        var pipelineStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var stepStopwatch = new System.Diagnostics.Stopwatch();
        NotifyState(state);

        try
        {
            // Step 0: Duplicate detection via file hash
            var fileHash = await ComputeFileHashAsync(filePath, ct);
            var existingDuplicate = await _repository.GetByHashAsync(fileHash, ct);
            if (existingDuplicate is not null && !forceReprocess)
            {
                _logger.LogInformation("Duplicate detected: {File} matches existing {Existing} (hash: {Hash})",
                    Path.GetFileName(filePath), existingDuplicate.OriginalFileName, fileHash);
                return Result.Fail($"Duplicate file: already processed as '{existingDuplicate.OriginalFileName}' on {existingDuplicate.ProcessedAt:g}");
            }

            // If force reprocessing, clean up old records (DB + vector store)
            if (forceReprocess && existingDuplicate is not null)
            {
                _logger.LogInformation("Force reprocessing {File} — removing old record {Id}",
                    Path.GetFileName(filePath), existingDuplicate.Id);
                await _vectorStore.DeleteAsync(existingDuplicate.Id.ToString(), ct);
                await _repository.DeleteAsync(existingDuplicate.Id, ct);
            }

            // Also check by path for failed files being re-added
            if (forceReprocess)
            {
                var existingByPath = await _repository.GetByPathAsync(filePath, ct);
                if (existingByPath is not null)
                {
                    await _vectorStore.DeleteAsync(existingByPath.Id.ToString(), ct);
                    await _repository.DeleteAsync(existingByPath.Id, ct);
                }
            }

            // Step 1: Detect file type
            state.Status = ProcessingStatus.Detecting;
            NotifyState(state);
            stepStopwatch.Restart();
            var (category, mimeType) = await _detector.DetectAsync(filePath, ct);
            state.StepTimings["Detect"] = stepStopwatch.Elapsed;
            state.FileCategory = category;
            state.MimeType = mimeType;
            state.Status = ProcessingStatus.TypeIdentified;
            NotifyState(state);
            _logger.LogInformation("Detected {File} as {Category} ({Mime})",
                Path.GetFileName(filePath), category, mimeType);

            if (category == FileCategory.Unknown)
                return Result.Fail($"Unsupported file type: {mimeType}");

            // Step 2: Extract content
            state.Status = ProcessingStatus.Extracting;
            NotifyState(state);
            stepStopwatch.Restart();
            var extractor = _extractors.FirstOrDefault(e => e.SupportedCategory == category);
            if (extractor is null)
                return Result.Fail($"No extractor for category: {category}");

            var extractResult = await extractor.ExtractAsync(filePath, ct);
            if (extractResult.IsFailed)
                return extractResult.ToResult<ProcessedFile>();

            state.ExtractedText = extractResult.Value;
            state.StepTimings["Extract"] = stepStopwatch.Elapsed;
            state.Status = ProcessingStatus.ContentExtracted;
            NotifyState(state);

            _logger.LogInformation("Extracted {Len} chars from {File}",
                state.ExtractedText.Length, Path.GetFileName(filePath));

            // Step 3: Classify document — deep content-first analysis
            state.Status = ProcessingStatus.Classifying;
            NotifyState(state);
            stepStopwatch.Restart();
            var classifyResult = await ClassifyAsync(state.ExtractedText, filePath, ct);
            state.StepTimings["Classify"] = stepStopwatch.Elapsed;
            if (classifyResult.IsSuccess)
            {
                state.DocumentType = classifyResult.Value.Type;
                state.ClassificationConfidence = classifyResult.Value.Confidence;
                state.SkillName = _skillRegistry.GetSkillNameForDocumentType(classifyResult.Value.Type) ?? "";
            }
            state.Status = ProcessingStatus.Classified;
            NotifyState(state);

            _logger.LogInformation("Classified {File} as {Type} (confidence: {Conf:P0})",
                Path.GetFileName(filePath), state.DocumentType, state.ClassificationConfidence);

            if (state.ClassificationConfidence < 0.5)
                _logger.LogWarning("Low-confidence classification for {File}: {Type} ({Conf:P0}) — flagged for human review",
                    Path.GetFileName(filePath), state.DocumentType, state.ClassificationConfidence);

            // Step 4: Extract structured data + summarize (with skill instructions)
            // For FAQ documents, use page-level Q&A extraction (fast text model, not slow vision)
            state.Status = ProcessingStatus.ExtractingStructured;
            NotifyState(state);
            stepStopwatch.Restart();

            var isFaqDocument = IsFaqCandidate(state.DocumentType, state.ExtractedText, filePath);

            Result<StructuredResult> structuredResult;
            if (isFaqDocument)
            {
                _logger.LogInformation("FAQ document detected — using page-level Q&A extraction for {File}", Path.GetFileName(filePath));
                structuredResult = await ExtractFaqStructuredAsync(state, ct);
            }
            else
            {
                structuredResult = await ExtractStructuredAsync(state, ct);
            }
            state.StepTimings["Structured"] = stepStopwatch.Elapsed;
            if (structuredResult.IsSuccess)
            {
                var sr = structuredResult.Value;

                // If the LLM returned structured fields flat (no "json" wrapper),
                // rebuild from extension data. Local models (qwen3:4b) often ignore
                // the nested format and return fields alongside summary/tags.
                if (sr.Json.ValueKind == JsonValueKind.Undefined && sr.ExtensionData is { Count: > 0 })
                {
                    _logger.LogInformation("Rebuilding JSON from {Count} flat fields (LLM skipped nested wrapper)",
                        sr.ExtensionData.Count);
                    sr.Json = JsonSerializer.SerializeToElement(sr.ExtensionData);
                }

                state.StructuredDataJson = sr.Json.ValueKind != JsonValueKind.Undefined
                    ? JsonSerializer.Serialize(sr.Json)
                    : "{}";
                state.Summary = sr.Summary;
                state.Tags = sr.Tags;

                // Extract confidence data from the json._confidence field if present
                if (sr.Json.ValueKind == JsonValueKind.Object && sr.Json.TryGetProperty("_confidence", out var confProp))
                {
                    state.ConfidenceDataJson = JsonSerializer.Serialize(confProp);

                    // Remove _confidence from the main structured data to keep it clean
                    var jsonDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                        state.StructuredDataJson);
                    if (jsonDict is not null)
                    {
                        jsonDict.Remove("_confidence");
                        state.StructuredDataJson = JsonSerializer.Serialize(jsonDict);
                    }
                }
            }
            else
            {
                _logger.LogWarning("Structured extraction failed for {File}: {Error}. Generating fallback summary.",
                    Path.GetFileName(filePath), structuredResult.Errors.First().Message);

                // Fallback: generate a basic summary via a simpler prompt
                state.Summary = await GenerateFallbackSummaryAsync(state.ExtractedText, state.DocumentType, filePath, ct);
                state.StructuredDataJson = "{}";
            }

            // Ensure tags are never empty — generate defaults from document type and filename
            if (state.Tags.Count == 0)
            {
                state.Tags = GenerateDefaultTags(state.DocumentType, filePath, category);
                _logger.LogInformation("Generated default tags for {File}: [{Tags}]",
                    Path.GetFileName(filePath), string.Join(", ", state.Tags));
            }

            state.Status = ProcessingStatus.StructuredExtracted;
            NotifyState(state);

            // Step 5: Store to DB
            state.Status = ProcessingStatus.Storing;
            NotifyState(state);
            stepStopwatch.Restart();
            var processedFile = await StoreAsync(state, filePath, fileHash, ct);
            state.StepTimings["Store"] = stepStopwatch.Elapsed;

            // Step 6: Embed for RAG (summary only — full text stored in SQLite)
            stepStopwatch.Restart();
            await EmbedForRagAsync(processedFile, ct);
            state.StepTimings["Embed"] = stepStopwatch.Elapsed;

            // Step 6b: Cross-document linking via shared entities
            await LinkRelatedDocumentsAsync(processedFile, ct);

            // Step 7: Move file to organized folder structure (skill-aware)
            // If KeepFilesInPlace is enabled, files stay in their original location
            if (!GetWatcherOptions().KeepFilesInPlace)
            {
                var organizationRule = await GetOrganizationRuleAsync(state, ct);
                var destPath = MoveFileToOrganizedFolder(filePath, state.DocumentType, state.Tags, organizationRule);
                if (destPath is not null)
                {
                    processedFile.StoredFilePath = destPath;
                    var updateResult = await _repository.UpdateAsync(processedFile, ct);
                    if (updateResult.IsFailed)
                        return updateResult.ToResult<ProcessedFile>();
                }
            }
            else
            {
                // Keep in place: store the original path as the stored path
                processedFile.StoredFilePath = filePath;
                var updateResult = await _repository.UpdateAsync(processedFile, ct);
                if (updateResult.IsFailed)
                    return updateResult.ToResult<ProcessedFile>();
                _logger.LogInformation("File kept in place (KeepFilesInPlace=true): {File}", Path.GetFileName(filePath));
            }

            state.Status = ProcessingStatus.Completed;
            NotifyState(state);
            pipelineStopwatch.Stop();

            _metrics.Record(new PipelineRunMetric(
                Path.GetFileName(filePath), state.DocumentType, true,
                pipelineStopwatch.Elapsed, state.StepTimings, DateTime.UtcNow));

            _logger.LogInformation("Completed processing {File} → {Type}, tags: [{Tags}], duration: {Duration:F1}s",
                Path.GetFileName(filePath), state.DocumentType, string.Join(", ", state.Tags),
                pipelineStopwatch.Elapsed.TotalSeconds);

            return Result.Ok(processedFile);
        }
        catch (Exception ex)
        {
            state.Status = ProcessingStatus.Failed;
            state.ErrorMessage = ex.Message;
            NotifyState(state);
            pipelineStopwatch.Stop();

            _metrics.Record(new PipelineRunMetric(
                Path.GetFileName(filePath), state.DocumentType, false,
                pipelineStopwatch.Elapsed, state.StepTimings, DateTime.UtcNow));

            _logger.LogError(ex, "Failed to process {File}", filePath);
            if (!GetWatcherOptions().KeepFilesInPlace)
                MoveFileToFailedFolder(filePath);
            else
                _logger.LogInformation("File kept in place after failure (KeepFilesInPlace=true): {File}", Path.GetFileName(filePath));
            return Result.Fail($"Processing failed: {ex.Message}");
        }
    }

    public async Task<Result<(FileCategory Category, string MimeType, string FileHash)>> DetectFileTypeAsync(
        FileProcessingState state,
        bool forceReprocess,
        CancellationToken ct = default)
    {
        state.FileName = string.IsNullOrWhiteSpace(state.FileName)
            ? Path.GetFileName(state.FilePath)
            : state.FileName;
        state.ForceReprocess = forceReprocess;
        state.StartedAt = state.StartedAt == default ? DateTime.UtcNow : state.StartedAt;
        state.DetectedAt = state.DetectedAt == default ? DateTime.UtcNow : state.DetectedAt;

        state.Status = ProcessingStatus.Detecting;
        NotifyState(state);

        var stepStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var fileHash = await ComputeFileHashAsync(state.FilePath, ct);
        state.FileHash = fileHash;

        var existingDuplicate = await _repository.GetByHashAsync(fileHash, ct);
        if (existingDuplicate is not null && !forceReprocess)
        {
            return Result.Fail<(FileCategory Category, string MimeType, string FileHash)>(
                $"Duplicate file: already processed as '{existingDuplicate.OriginalFileName}' on {existingDuplicate.ProcessedAt:g}");
        }

        if (forceReprocess && existingDuplicate is not null)
        {
            _logger.LogInformation("Force reprocessing {File} — removing old record {Id}",
                state.FileName, existingDuplicate.Id);
            await _vectorStore.DeleteAsync(existingDuplicate.Id.ToString(), ct);
            await _repository.DeleteAsync(existingDuplicate.Id, ct);
        }

        if (forceReprocess)
        {
            var existingByPath = await _repository.GetByPathAsync(state.FilePath, ct);
            if (existingByPath is not null)
            {
                await _vectorStore.DeleteAsync(existingByPath.Id.ToString(), ct);
                await _repository.DeleteAsync(existingByPath.Id, ct);
            }
        }

        var (category, mimeType) = await _detector.DetectAsync(state.FilePath, ct);
        state.StepTimings["Detect"] = stepStopwatch.Elapsed;
        state.FileCategory = category;
        state.MimeType = mimeType;
        state.Status = ProcessingStatus.TypeIdentified;
        NotifyState(state);

        _logger.LogInformation("Detected {File} as {Category} ({Mime})",
            state.FileName, category, mimeType);

        if (category == FileCategory.Unknown)
            return Result.Fail<(FileCategory Category, string MimeType, string FileHash)>($"Unsupported file type: {mimeType}");

        return Result.Ok((category, mimeType, fileHash));
    }

    public async Task<Result<string>> ExtractContentAsync(FileProcessingState state, CancellationToken ct = default)
    {
        state.Status = ProcessingStatus.Extracting;
        NotifyState(state);

        var stepStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var extractor = _extractors.FirstOrDefault(e => e.SupportedCategory == state.FileCategory);
        if (extractor is null)
            return Result.Fail<string>($"No extractor for category: {state.FileCategory}");

        var extractResult = await extractor.ExtractAsync(state.FilePath, ct);
        if (extractResult.IsFailed)
            return extractResult;

        state.ExtractedText = extractResult.Value;
        state.StepTimings["Extract"] = stepStopwatch.Elapsed;
        state.Status = ProcessingStatus.ContentExtracted;
        NotifyState(state);

        _logger.LogInformation("Extracted {Len} chars from {File}",
            state.ExtractedText.Length, state.FileName);

        return extractResult;
    }

    public async Task<ClassificationResult> ClassifyDocumentAsync(FileProcessingState state, CancellationToken ct = default)
    {
        state.Status = ProcessingStatus.Classifying;
        NotifyState(state);

        var stepStopwatch = System.Diagnostics.Stopwatch.StartNew();

        if (state.ForceReprocess && !string.IsNullOrWhiteSpace(state.PreferredDocumentType))
        {
            var preferredType = state.PreferredDocumentType.Trim();
            var preferredSkill = _skillRegistry.GetSkillNameForDocumentType(preferredType);
            if (!string.IsNullOrWhiteSpace(preferredSkill))
            {
                state.StepTimings["Classify"] = stepStopwatch.Elapsed;
                state.DocumentType = preferredType;
                state.ClassificationConfidence = 1.0;
                state.SkillName = preferredSkill;
                state.Status = ProcessingStatus.Classified;
                NotifyState(state);

                _logger.LogInformation(
                    "Using preferred document type {Type} for {File} during reprocess with skill {Skill}",
                    state.DocumentType,
                    state.FileName,
                    state.SkillName);

                return new ClassificationResult
                {
                    Type = state.DocumentType,
                    DocumentType = state.DocumentType,
                    Confidence = state.ClassificationConfidence,
                    Reasoning = "User-selected document type reused during reprocess"
                };
            }

            _logger.LogWarning(
                "Preferred document type {Type} for {File} has no mapped skill; falling back to model classification",
                preferredType,
                state.FileName);
        }

        var classifyResult = await ClassifyAsync(state.ExtractedText, state.FilePath, ct);
        state.StepTimings["Classify"] = stepStopwatch.Elapsed;

        if (classifyResult.IsSuccess)
        {
            state.DocumentType = classifyResult.Value.Type;
            state.ClassificationConfidence = classifyResult.Value.Confidence;
            state.SkillName = _skillRegistry.GetSkillNameForDocumentType(classifyResult.Value.Type) ?? "";
        }
        else
        {
            state.DocumentType = WellKnownDocumentTypes.Unknown;
            state.ClassificationConfidence = 0;
            state.SkillName = "";
        }

        state.Status = ProcessingStatus.Classified;
        NotifyState(state);

        _logger.LogInformation("Classified {File} as {Type} (confidence: {Conf:P0})",
            state.FileName, state.DocumentType, state.ClassificationConfidence);

        if (state.ClassificationConfidence < 0.5)
            _logger.LogWarning("Low-confidence classification for {File}: {Type} ({Conf:P0}) — flagged for human review",
                state.FileName, state.DocumentType, state.ClassificationConfidence);

        return new ClassificationResult
        {
            Type = state.DocumentType,
            DocumentType = state.DocumentType,
            Confidence = state.ClassificationConfidence,
            Reasoning = classifyResult.IsSuccess ? classifyResult.Value.Reasoning : "Classification defaulted to Unknown"
        };
    }

    public async Task<StructuredResult> ExtractStructuredDataAsync(FileProcessingState state, CancellationToken ct = default)
    {
        state.Status = ProcessingStatus.ExtractingStructured;
        NotifyState(state);

        var stepStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var isFaqDocument = IsFaqCandidate(state.DocumentType, state.ExtractedText, state.FilePath);

        Result<StructuredResult> structuredResult;
        if (isFaqDocument)
        {
            _logger.LogInformation("FAQ document detected — using page-level Q&A extraction for {File}", state.FileName);
            structuredResult = await ExtractFaqStructuredAsync(state, ct);
        }
        else
        {
            structuredResult = await ExtractStructuredAsync(state, ct);
        }

        state.StepTimings["Structured"] = stepStopwatch.Elapsed;
        if (structuredResult.IsSuccess)
        {
            var sr = structuredResult.Value;

            if (sr.Json.ValueKind == JsonValueKind.Undefined && sr.ExtensionData is { Count: > 0 })
            {
                _logger.LogInformation("Rebuilding JSON from {Count} flat fields (LLM skipped nested wrapper)",
                    sr.ExtensionData.Count);
                sr.Json = JsonSerializer.SerializeToElement(sr.ExtensionData);
            }

            if (!string.IsNullOrWhiteSpace(state.SkillName))
            {
                var skillInstructions = await _skillRegistry.GetSkillInstructionsAsync(state.SkillName, ct) ?? string.Empty;
                sr = NormalizeStructuredResultForSkill(sr, skillInstructions);
            }

            state.StructuredDataJson = sr.Json.ValueKind != JsonValueKind.Undefined
                ? JsonSerializer.Serialize(sr.Json)
                : "{}";
            state.Summary = sr.Summary;
            state.Tags = sr.Tags;
            state.ConfidenceDataJson = "{}";

            if (sr.Json.ValueKind == JsonValueKind.Object && sr.Json.TryGetProperty("_confidence", out var confProp))
            {
                state.ConfidenceDataJson = JsonSerializer.Serialize(confProp);

                var jsonDict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(state.StructuredDataJson);
                if (jsonDict is not null)
                {
                    jsonDict.Remove("_confidence");
                    state.StructuredDataJson = JsonSerializer.Serialize(jsonDict);
                }
            }
        }
        else
        {
            _logger.LogWarning("Structured extraction failed for {File}: {Error}. Generating fallback summary.",
                state.FileName, structuredResult.Errors.First().Message);

            state.Summary = await GenerateFallbackSummaryAsync(state.ExtractedText, state.DocumentType, state.FilePath, ct);
            state.StructuredDataJson = "{}";
            state.ConfidenceDataJson = "{}";
            state.Tags = [];
        }

        if (state.Tags.Count == 0)
        {
            state.Tags = GenerateDefaultTags(state.DocumentType, state.FilePath, state.FileCategory);
            _logger.LogInformation("Generated default tags for {File}: [{Tags}]",
                state.FileName, string.Join(", ", state.Tags));
        }

        state.Status = ProcessingStatus.StructuredExtracted;
        NotifyState(state);

        var structuredJson = JsonSerializer.Deserialize<JsonElement>(state.StructuredDataJson);
        return new StructuredResult
        {
            Summary = state.Summary,
            Tags = [.. state.Tags],
            Json = structuredJson
        };
    }

    public async Task<Result<ProcessedFile>> StoreProcessedFileAsync(FileProcessingState state, CancellationToken ct = default)
    {
        try
        {
            state.Status = ProcessingStatus.Storing;
            NotifyState(state);

            var stepStopwatch = System.Diagnostics.Stopwatch.StartNew();
            var processedFile = await StoreAsync(state, state.FilePath, state.FileHash, ct);
            state.StepTimings["Store"] = stepStopwatch.Elapsed;

            stepStopwatch.Restart();
            await EmbedForRagAsync(processedFile, ct);
            state.StepTimings["Embed"] = stepStopwatch.Elapsed;

            await LinkRelatedDocumentsAsync(processedFile, ct);

            if (!GetWatcherOptions().KeepFilesInPlace)
            {
                var organizationRule = await GetOrganizationRuleAsync(state, ct);
                var destPath = MoveFileToOrganizedFolder(state.FilePath, state.DocumentType, state.Tags, organizationRule);
                if (destPath is not null)
                {
                    processedFile.StoredFilePath = destPath;
                    var updateResult = await _repository.UpdateAsync(processedFile, ct);
                    if (updateResult.IsFailed)
                        return Result.Fail<ProcessedFile>(updateResult.Errors);
                }
            }
            else
            {
                processedFile.StoredFilePath = state.FilePath;
                var updateResult = await _repository.UpdateAsync(processedFile, ct);
                if (updateResult.IsFailed)
                    return Result.Fail<ProcessedFile>(updateResult.Errors);

                _logger.LogInformation("File kept in place (KeepFilesInPlace=true): {File}", state.FileName);
            }

            state.ProcessedFileId = processedFile.Id;
            state.CompletedAt = DateTime.UtcNow;
            state.Status = ProcessingStatus.Completed;
            NotifyState(state);
            RecordSuccess(state);
            _notifications?.NotifyFileProcessed(state.FilePath, true, null);

            _logger.LogInformation("Completed processing {File} → {Type}, tags: [{Tags}], duration: {Duration:F1}s",
                state.FileName, state.DocumentType, string.Join(", ", state.Tags),
                (state.CompletedAt.Value - state.StartedAt).TotalSeconds);

            return Result.Ok(processedFile);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to store {File}", state.FilePath);
            return Result.Fail<ProcessedFile>($"Storage failed: {ex.Message}");
        }
    }

    public void MarkFailed(FileProcessingState state, string step, string error)
    {
        state.Status = ProcessingStatus.Failed;
        state.ErrorMessage = error;
        state.FailedStep = step;
        state.CompletedAt = DateTime.UtcNow;
        NotifyState(state);
        RecordFailure(state);
        _notifications?.NotifyFileProcessed(state.FilePath, false, error);
    }

    private void RecordSuccess(FileProcessingState state)
    {
        _metrics.Record(new PipelineRunMetric(
            string.IsNullOrWhiteSpace(state.FileName) ? Path.GetFileName(state.FilePath) : state.FileName,
            state.DocumentType,
            true,
            (state.CompletedAt ?? DateTime.UtcNow) - state.StartedAt,
            new Dictionary<string, TimeSpan>(state.StepTimings),
            DateTime.UtcNow));
    }

    private void RecordFailure(FileProcessingState state)
    {
        _metrics.Record(new PipelineRunMetric(
            string.IsNullOrWhiteSpace(state.FileName) ? Path.GetFileName(state.FilePath) : state.FileName,
            state.DocumentType,
            false,
            (state.CompletedAt ?? DateTime.UtcNow) - state.StartedAt,
            new Dictionary<string, TimeSpan>(state.StepTimings),
            DateTime.UtcNow));
    }

    private async Task<Result<ClassificationResult>> ClassifyAsync(string text, string filePath, CancellationToken ct)
    {
        var truncated = text.Length > 4000 ? text[..4000] : text;
        var fileName = Path.GetFileName(filePath);
        var extension = Path.GetExtension(filePath).ToLowerInvariant();

        var classificationCategories = BuildClassificationCategories();
        var dynamicCategories = BuildDynamicClassificationCategories(classificationCategories);
        var preferredTypes = classificationCategories
            .Select(category => category.Type)
            .Where(type => !string.Equals(type, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var systemPrompt = $$"""
            You are an expert document classification system. You MUST read and analyze the actual content provided below before classifying.
            
            IMPORTANT: Base your classification primarily on the CONTENT of the document, not just the filename.
            Analyze the text carefully for:
            - Key phrases, terminology, and language patterns
            - Document structure (headers, sections, formatting cues)
            - Specific identifiers (invoice numbers, amounts, dates, names, addresses)
            - Domain-specific vocabulary
            
            Supported document types (prefer one of these exact type names when it clearly fits):
            {{string.Join(", ", preferredTypes)}}

            Known document types and their descriptions:
            {{dynamicCategories}}
            
            KEY DISTINCTION — Bill vs Invoice:
            - "Bill" = recurring utility/service charges: electricity, water, gas, internet, phone, TV, insurance, condominium fees.
              These come from utility companies/service providers with account numbers, billing periods, consumption/usage data.
            - "Invoice" = commercial purchases or one-time services: product orders, consulting fees, subscriptions, freelancer invoices.
              These come from sellers/vendors with line items, quantities, order numbers.
            - When in doubt between Bill and Invoice for a utility-like document, ALWAYS choose "Bill".
            
            Only create a NEW PascalCase type when none of the supported document types fit the document.
            If an existing supported type fits, return that exact type name instead of inventing a variant.
            If the document is genuinely different (e.g., "Spreadsheet", "Presentation", "Diagram", "Checklist",
            "Specification", "Permit"), use the most accurate PascalCase type name (e.g., "TaxReturn", "MeetingNotes").
            
            CRITICAL: Read the content thoroughly. A document about work experience and skills is a Resume, NOT an Invoice.
            A document with utility charges, meter readings, or consumption data is a Bill, NOT an Invoice.
            
            Respond with ONLY valid JSON (no markdown, no explanation):
            {"type": "Resume", "confidence": 0.95, "reasoning": "Contains work experience, skills section, education history"}
            """;

        var userPrompt = $"Filename: {fileName} (extension: {extension})\n\nDocument content to analyze:\n---\n{truncated}\n---";

        var result = await _llm.GenerateJsonAsync<ClassificationResult>(systemPrompt, userPrompt, _processingOptions.ExtractionTemperature * 0.5f, ct);
        if (result.IsFailed)
        {
            _logger.LogWarning("Classification failed for {File}: {Error}. Defaulting to Unknown.",
                fileName, result.Errors.FirstOrDefault()?.Message ?? "unknown error");
            return result;
        }

        var rawType = GetRawClassificationType(result.Value);
        var normalizedType = NormalizeDocumentType(rawType, preferredTypes);
        if (!string.Equals(rawType, normalizedType, StringComparison.Ordinal))
        {
            _logger.LogDebug("Normalized classification type {RawType} -> {NormalizedType}", rawType, normalizedType);
        }

        var adjustedType = AdjustClassificationForSparseImageText(normalizedType, text, extension);
        if (!string.Equals(normalizedType, adjustedType, StringComparison.Ordinal))
        {
            _logger.LogInformation(
                "Adjusted sparse image classification for {File} from {OriginalType} to {AdjustedType} because OCR text was short and lacked document anchors",
                fileName,
                normalizedType,
                adjustedType);

            result.Value.Confidence = Math.Min(result.Value.Confidence, 0.6);
            result.Value.Reasoning = string.IsNullOrWhiteSpace(result.Value.Reasoning)
                ? "Sparse image text lacked document anchors; treated as Photo."
                : result.Value.Reasoning + " Sparse image text lacked document anchors; treated as Photo.";
        }

        result.Value.Type = adjustedType;
        return result;
    }

    private static string AdjustClassificationForSparseImageText(string normalizedType, string extractedText, string extension)
    {
        if (!ImageClassificationExtensions.Contains(extension)
            || string.Equals(normalizedType, WellKnownDocumentTypes.Photo, StringComparison.OrdinalIgnoreCase))
        {
            return normalizedType;
        }

        var cleanText = CleanExtractedText(extractedText);
        if (string.IsNullOrWhiteSpace(cleanText))
            return WellKnownDocumentTypes.Photo;

        if (cleanText.Length > 80)
            return normalizedType;

        if (ContainsClassificationAnchor(cleanText, BillingClassificationAnchors)
            || ContainsClassificationAnchor(cleanText, TechnicalClassificationAnchors)
            || ContainsClassificationAnchor(cleanText, GenericDocumentClassificationAnchors))
        {
            return normalizedType;
        }

        var tokenCount = Regex.Matches(cleanText, @"\p{L}[\p{L}\p{Nd}/-]*").Count;
        return tokenCount < 8 ? WellKnownDocumentTypes.Photo : normalizedType;
    }

    private static bool ContainsClassificationAnchor(string text, IEnumerable<string> anchors)
        => anchors.Any(anchor => text.Contains(anchor, StringComparison.OrdinalIgnoreCase));

    internal List<(string Type, string Description)> BuildClassificationCategories()
    {
        var categories = new List<(string Type, string Description)>();
        var coveredTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var skillName in _skillRegistry.GetLoadedSkillNames())
        {
            if (string.Equals(skillName, DocumentClassifierSkillName, StringComparison.OrdinalIgnoreCase))
                continue;

            var (description, docTypes) = _skillRegistry.GetSkillInfo(skillName);
            if (docTypes.Count == 0) continue;

            foreach (var dt in docTypes)
            {
                if (coveredTypes.Add(dt))
                {
                    var desc = !string.IsNullOrEmpty(description) ? description : $"Documents of type {dt}";
                    categories.Add((dt, desc));
                }
            }
        }

        foreach (var wellKnown in WellKnownDocumentTypes.All)
        {
            if (coveredTypes.Add(wellKnown))
                categories.Add((wellKnown, $"{wellKnown} documents"));
        }

        return categories;
    }

    private static string BuildDynamicClassificationCategories(IReadOnlyList<(string Type, string Description)> categories)
    {
        if (categories.Count == 0)
            return string.Join(", ", WellKnownDocumentTypes.All);

        var sb = new System.Text.StringBuilder();
        foreach (var category in categories)
            sb.AppendLine($"- **{category.Type}**: {category.Description}");

        return sb.ToString().TrimEnd();
    }

    internal static string GetRawClassificationType(ClassificationResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Type) &&
            !string.Equals(result.Type, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
        {
            return result.Type.Trim();
        }

        if (!string.IsNullOrWhiteSpace(result.DocumentType))
            return result.DocumentType.Trim();

        return result.Type.Trim();
    }

    internal static string NormalizeDocumentType(string rawType, IReadOnlyList<string> preferredTypes)
    {
        if (string.IsNullOrWhiteSpace(rawType))
            return WellKnownDocumentTypes.Unknown;

        if (string.Equals(rawType, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
            return WellKnownDocumentTypes.Unknown;

        var candidates = preferredTypes
            .Append(WellKnownDocumentTypes.Unknown)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var exactMatch = candidates.FirstOrDefault(type => string.Equals(type, rawType, StringComparison.OrdinalIgnoreCase));
        if (exactMatch is not null)
            return exactMatch;

        var normalizedRaw = NormalizeTypeKey(rawType);
        if (string.IsNullOrEmpty(normalizedRaw))
            return WellKnownDocumentTypes.Unknown;

        var normalizedMatch = candidates.FirstOrDefault(type => NormalizeTypeKey(type) == normalizedRaw);
        if (normalizedMatch is not null)
            return normalizedMatch;

        var rawTokens = TokenizeType(rawType);
        foreach (var preferredType in preferredTypes)
        {
            var candidateKey = NormalizeTypeKey(preferredType);
            if (rawTokens.Contains(candidateKey))
                return preferredType;
        }

        return ToPascalCase(rawType);
    }

    private static string NormalizeTypeKey(string value)
        => new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static HashSet<string> TokenizeType(string value)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                     value, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+"))
        {
            var token = NormalizeTypeKey(match.Value);
            if (!string.IsNullOrEmpty(token))
                tokens.Add(token);
        }

        foreach (var part in value.Split([' ', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = NormalizeTypeKey(part);
            if (!string.IsNullOrEmpty(token))
                tokens.Add(token);
        }

        if (tokens.Count == 0)
        {
            var normalized = NormalizeTypeKey(value);
            if (!string.IsNullOrEmpty(normalized))
                tokens.Add(normalized);
        }

        return tokens;
    }

    private static string ToPascalCase(string value)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(value, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+");
        var words = matches
            .Select(match => match.Value)
            .Where(word => !string.IsNullOrWhiteSpace(word))
            .ToList();

        if (words.Count == 0)
        {
            words = value.Split([' ', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        if (words.Count == 0)
            return WellKnownDocumentTypes.Unknown;

        var sb = new System.Text.StringBuilder();
        foreach (var word in words)
        {
            if (word.All(char.IsDigit))
            {
                sb.Append(word);
                continue;
            }

            sb.Append(char.ToUpperInvariant(word[0]));
            if (word.Length > 1)
                sb.Append(word[1..].ToLowerInvariant());
        }

        return sb.Length == 0 ? WellKnownDocumentTypes.Unknown : sb.ToString();
    }

    private async Task<Result<StructuredResult>> ExtractStructuredAsync(FileProcessingState state, CancellationToken ct)
    {
        var parsedSkillInstructions = new ParsedSkillInstructions(string.Empty, new SkillInstructionOptions());
        if (!string.IsNullOrEmpty(state.SkillName))
        {
            var instructions = await _skillRegistry.GetSkillInstructionsAsync(state.SkillName, ct);
            parsedSkillInstructions = SkillInstructionOptionsParser.Parse(instructions);
        }

        var skillContract = SkillExtractionContractParser.Parse(parsedSkillInstructions.Instructions);
        var skillContractGuidance = BuildSkillContractGuidance(skillContract);
        var exampleResponse = BuildStructuredVisionExampleResponse(skillContract);

        var skillInstructions = string.IsNullOrWhiteSpace(parsedSkillInstructions.Instructions)
            ? ""
            : $"\n\nSkill-specific extraction instructions:\n{parsedSkillInstructions.Instructions}";

        if (parsedSkillInstructions.Options.StructuredVisionMode != StructuredVisionMode.Off)
        {
            if (!CanUseStructuredVision(state, out var structuredVisionReason))
            {
                if (parsedSkillInstructions.Options.StructuredVisionMode == StructuredVisionMode.Force)
                {
                    return Result.Fail<StructuredResult>(
                        $"Structured vision is forced for skill '{state.SkillName}', but it cannot run: {structuredVisionReason}");
                }

                _logger.LogInformation(
                    "Structured vision is preferred for {File} but skipped: {Reason}. Falling back to text extraction.",
                    state.FileName,
                    structuredVisionReason);
            }
            else
            {
                var structuredVisionResult = await ExtractStructuredFromImageAsync(
                    state,
                    parsedSkillInstructions.Instructions,
                    skillContract,
                    parsedSkillInstructions.Options,
                    ct);
                if (structuredVisionResult.IsSuccess
                    && !string.IsNullOrWhiteSpace(structuredVisionResult.Value.Summary)
                    && structuredVisionResult.Value.Tags.Count > 0)
                {
                    _logger.LogInformation("Structured image extraction succeeded for {File} using skill {Skill} in {Mode} mode",
                        state.FileName, state.SkillName, parsedSkillInstructions.Options.StructuredVisionMode);
                    return structuredVisionResult;
                }

                if (parsedSkillInstructions.Options.StructuredVisionMode == StructuredVisionMode.Force)
                {
                    return structuredVisionResult.IsFailed
                        ? structuredVisionResult
                        : Result.Fail<StructuredResult>(
                            $"Structured vision is forced for skill '{state.SkillName}', but it returned incomplete structured data.");
                }

                _logger.LogWarning("Structured vision extraction failed or returned incomplete data for {File}; falling back to text extraction",
                    state.FileName);
            }
        }

        // Clean the text: remove binary noise, excessive whitespace, non-printable chars
        var cleanText = CleanExtractedText(state.ExtractedText);
        var truncated = cleanText.Length > 6000 ? cleanText[..6000] : cleanText;

        var systemPrompt =
            "You are a document data extraction system. Your job is to extract structured information from document text.\n" +
            $"Document type: {state.DocumentType}\n" +
            skillInstructions + "\n\n" +
            skillContractGuidance + "\n" +
            "IMPORTANT RULES:\n" +
            "- The text may contain OCR artifacts, encoding noise, or garbled characters. IGNORE those sections and focus on the readable content.\n" +
            "- Markers like [BARCODE_DATA], [ENCODED_DATA_REMOVED], [REF_CODE] indicate removed binary data — skip them.\n" +
            "- Respond in the SAME LANGUAGE as the document content.\n" +
            "- NEVER return an error message. Always extract whatever information you can find.\n\n" +
            "- Use the required fields and validation rules from the skill contract as the schema of truth.\n" +
            "- If a required field is unreadable or missing, include it with null instead of inventing a value.\n" +
            "- Any example values in the skill are schema placeholders only; do not copy them unless they are explicitly present in the document text.\n\n" +
            "EXTRACT these 3 fields:\n" +
            "1. \"summary\": 3-5 sentences covering the document's purpose, key details (names, amounts, dates, entities).\n" +
            "2. \"tags\": array of 4-8 descriptive tags including category, sub-category, key entities, and date descriptors.\n" +
            "3. \"json\": a NESTED object with key-value pairs of extracted structured fields.\n" +
            "   For bills/invoices: entity_name, entity_nif_tax_id, total_amount, currency, due_date, invoice_number, period, consumption\n" +
            "   For receipts: merchant, total, date, payment_method, items\n" +
            "   For resumes: name, title, experience_years, skills, email\n" +
            "   For other types: extract the most relevant fields found in the document\n" +
            "   ALSO include a \"_confidence\" object inside \"json\" that maps each field name to a score from 0.0 to 1.0\n" +
            "   indicating how confident you are in the extracted value (1.0 = clearly stated in text, 0.5 = inferred, 0.0 = guessed).\n\n" +
            "CRITICAL — Your response MUST have EXACTLY this structure with 3 top-level keys (summary, tags, json).\n" +
            "The extracted fields MUST go inside the \"json\" object, NOT at the top level.\n" +
            "Any \"Output Format\" instructions in the skill above are describing what goes INSIDE the \"json\" key.\n\n" +
            "EXAMPLE response format:\n" +
            exampleResponse;

        string? lastFailureMessage = null;

        // Try extraction, with one retry if the model returns an error response
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var result = await _llm.GenerateJsonAsync<StructuredResult>(systemPrompt, truncated, _processingOptions.ExtractionTemperature, ct);

            if (result.IsFailed)
            {
                lastFailureMessage = result.Errors.First().Message;
                if (attempt == 0)
                {
                    _logger.LogWarning("Structured extraction failed for {Type} on first attempt: {Error}. Retrying with shorter text",
                        state.DocumentType,
                        lastFailureMessage);
                    truncated = cleanText.Length > 3000 ? cleanText[..3000] : cleanText;
                    continue;
                }

                break;
            }

            var normalizedResult = NormalizeStructuredResultForSkill(result.Value, skillContract);

            // Check if the model returned a valid extraction (not an error message)
            if (IsStructuredResultUsableForSkill(normalizedResult, skillContract, state.ExtractedText))
                return Result.Ok(normalizedResult);

            lastFailureMessage = $"Structured extraction returned incomplete data for {state.DocumentType}.";

            if (attempt == 0)
            {
                _logger.LogWarning("Structured extraction returned incomplete data for {Type}, retrying with shorter text",
                    state.DocumentType);
                truncated = cleanText.Length > 3000 ? cleanText[..3000] : cleanText;
                continue;
            }

            break;
        }

        var contractFallback = TryExtractStructuredFromTextPattern(cleanText, state.DocumentType, skillContract);
        if (contractFallback.IsSuccess)
        {
            _logger.LogInformation(
                "Structured extraction recovered {Type} using contract-guided OCR row parsing after model output was incomplete",
                state.DocumentType);
            return contractFallback;
        }

        return Result.Fail<StructuredResult>(lastFailureMessage ?? "Structured extraction failed after retries");
    }

    private static bool CanUseStructuredVision(FileProcessingState state, out string reason)
    {
        if (state.FileCategory != FileCategory.Image)
        {
            reason = $"current file category is {state.FileCategory}; image-only support is implemented right now";
            return false;
        }

        if (string.IsNullOrWhiteSpace(state.FilePath))
        {
            reason = "source file path is empty";
            return false;
        }

        if (!File.Exists(state.FilePath))
        {
            reason = $"source file was not found at '{state.FilePath}'";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private async Task<Result<StructuredResult>> ExtractStructuredFromImageAsync(
        FileProcessingState state,
        string skillInstructions,
        SkillExtractionContract skillContract,
        SkillInstructionOptions skillOptions,
        CancellationToken ct)
    {
        try
        {
            var imageBytes = await File.ReadAllBytesAsync(state.FilePath, ct);
            var mimeType = GetImageMimeType(state.FilePath);

            var cleanText = CleanExtractedText(state.ExtractedText);
            var extractedTextHintLimit = skillOptions.LayoutSensitive ? 800 : 1500;
            var extractedTextHint = cleanText.Length > extractedTextHintLimit ? cleanText[..extractedTextHintLimit] : cleanText;
            var layoutSpecificRules = BuildStructuredVisionLayoutRules(skillContract, skillOptions);
            var contractGuidance = BuildSkillContractGuidance(skillContract);
            var exampleResponse = BuildStructuredVisionExampleResponse(skillContract);
            var ocrPreviewLabel = skillOptions.LayoutSensitive
                ? "OCR text preview for label confirmation only. Do NOT use OCR token order to place values into columns:\n"
                : "OCR text preview for fallback only:\n";

            var systemPrompt =
                "You are a document data extraction system for layout-sensitive images.\n" +
                $"Document type: {state.DocumentType}\n" +
                "Preserve table structure, row-to-column relationships, grouped headers, and label/value alignment.\n" +
                "When the document contains a visible header row with repeated numeric columns, map each value by its visual cell position under the correct header.\n" +
                "Do not shift values left or right to fill blank cells.\n" +
                "For a visible numeric table cell that is blank, output 0 for that column rather than moving another number into it.\n" +
                "Use null only when the cell position or header is unreadable, ambiguous, or truly absent from the document.\n" +
                layoutSpecificRules +
                contractGuidance + "\n" +
                "Return ONLY valid JSON with EXACTLY these top-level keys: summary, tags, json.\n" +
                "The extracted fields MUST go inside the json object, not at the top level.\n" +
                "Use the visual layout in the image as the primary source of truth.\n" +
                "Any example values in the skill instructions or response format are schema placeholders only; NEVER copy them unless they are visibly present in this image.\n" +
                "Do not invent missing values.\n" +
                "Before returning, review the json against the skill contract and set unreadable required values to null instead of fabricating them.\n" +
                "ALSO include a _confidence object inside json mapping each extracted field name to a score from 0.0 to 1.0.\n" +
                "Do not wrap the response in markdown code fences.";

            var userPrompt =
                $"Extract structured data from this image-based document.\n\n" +
                $"Skill-specific extraction instructions:\n{skillInstructions}\n\n" +
                "Additional rules:\n" +
                "- Preserve table rows and columns when fields come from a grid or matrix.\n" +
                "- Prefer the original image layout over OCR text ordering when they disagree.\n" +
                "- Never assign numbers to columns by simple left-to-right sequence if the image shows blank cells between populated cells.\n" +
                "- Follow the required fields and validation rules from the skill contract as the output schema.\n" +
                "- Treat any example project number, task name, entity, or amount in the instructions as a schema illustration only. Do not copy literal example values unless they are visible in this image.\n" +
                "- Respond in the same language as the document.\n" +
                "- Return summary, tags, and json exactly as requested.\n\n" +
                (string.IsNullOrWhiteSpace(extractedTextHint)
                    ? string.Empty
                    : $"{ocrPreviewLabel}{extractedTextHint}\n\n") +
                "Example response format:\n" +
                exampleResponse;

            var response = await _llm.GenerateWithVisionAsync(
                systemPrompt,
                userPrompt,
                imageBytes,
                mimeType,
                _processingOptions.VisionTemperature,
                ct);

            if (response.IsFailed)
                return Result.Fail<StructuredResult>(response.Errors.Select(error => error.Message));

            var parsedResult = TryParseStructuredResult(response.Value);
            if (parsedResult.IsFailed)
                return parsedResult;

            var normalizedResult = NormalizeStructuredResultForSkill(parsedResult.Value, skillContract);
            if (!IsStructuredResultCompleteForSkill(normalizedResult, skillContract)
                || !IsStructuredResultUsableForSkill(normalizedResult, skillContract, state.ExtractedText))
            {
                return Result.Fail<StructuredResult>(
                    $"Structured vision returned incomplete structured data for skill '{state.SkillName}'.");
            }

            return Result.Ok(normalizedResult);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Structured vision extraction failed for {File}", state.FileName);
            return Result.Fail<StructuredResult>($"Structured vision extraction failed: {ex.Message}");
        }
    }

    private static Result<StructuredResult> TryParseStructuredResult(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return Result.Fail<StructuredResult>("Structured vision returned an empty response");

        var sanitized = rawJson.Trim();
        if (sanitized.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            sanitized = sanitized[7..].Trim();
        else if (sanitized.StartsWith("```", StringComparison.OrdinalIgnoreCase))
            sanitized = sanitized[3..].Trim();

        if (sanitized.EndsWith("```", StringComparison.OrdinalIgnoreCase))
            sanitized = sanitized[..^3].Trim();

        sanitized = System.Text.RegularExpressions.Regex.Replace(
            sanitized,
            @"<think>[\s\S]*?</think>",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        try
        {
            var result = JsonSerializer.Deserialize<StructuredResult>(sanitized, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return result is null
                ? Result.Fail<StructuredResult>("Structured vision returned unreadable JSON")
                : Result.Ok(result);
        }
        catch (JsonException ex)
        {
            return Result.Fail<StructuredResult>($"Structured vision returned invalid JSON: {ex.Message}");
        }
    }

    private static string GetImageMimeType(string filePath)
        => Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            _ => "image/jpeg"
        };

    private static string BuildStructuredVisionLayoutRules(string skillInstructions, SkillInstructionOptions skillOptions)
        => BuildStructuredVisionLayoutRules(SkillExtractionContractParser.Parse(skillInstructions), skillOptions);

    private static string BuildStructuredVisionLayoutRules(SkillExtractionContract skillContract, SkillInstructionOptions skillOptions)
    {
        var rules = new List<string>();

        if (skillOptions.LayoutSensitive)
        {
            rules.Add("This skill is marked layout-sensitive. Treat tables, matrices, and repeated rows as fixed visual structures whose alignment comes from the image, not from OCR token order.");
        }

        if (HasNestedRepeatedStructures(skillContract.RequiredFields))
        {
            rules.Add("When a required field is an array of objects, keep each visible row or repeated block together inside one JSON object.");
            rules.Add("Do not shift values across sibling fields or neighboring rows just to make the JSON look complete.");
            rules.Add("If a visibly aligned value is blank or unreadable, use null instead of copying a nearby value.");
        }

        return rules.Count == 0
            ? string.Empty
            : string.Join("\n", rules) + "\n";
    }

    private static string BuildSkillContractGuidance(SkillExtractionContract skillContract)
    {
        if (!skillContract.HasSchema && skillContract.ValidationRules.Count == 0)
            return string.Empty;

        var lines = new List<string>();

        if (skillContract.RequiredFields.Count > 0)
        {
            lines.Add("Required JSON fields from the skill contract:");
            AppendContractFieldLines(lines, skillContract.RequiredFields, string.Empty);
        }

        if (skillContract.OptionalFields.Count > 0)
        {
            lines.Add("Optional JSON fields from the skill contract:");
            AppendContractFieldLines(lines, skillContract.OptionalFields, string.Empty);
        }

        if (skillContract.ValidationRules.Count > 0)
        {
            lines.Add("Validation rules from the skill contract:");
            foreach (var rule in skillContract.ValidationRules.Take(10))
                lines.Add(rule);
        }

        lines.Add("Treat any example JSON in the skill as schema guidance only. Never copy literal example values unless they are present in the source.");
        return string.Join("\n", lines);
    }

    private static void AppendContractFieldLines(List<string> lines, IEnumerable<SkillFieldContract> fields, string indent)
    {
        foreach (var field in fields)
        {
            var label = field.IsArray ? $"{field.Name}[]" : field.Name;
            lines.Add($"{indent}- {label}");
            if (field.HasChildren)
                AppendContractFieldLines(lines, field.Children, indent + "  ");
        }
    }

    private static string BuildStructuredVisionExampleResponse(string skillInstructions)
        => BuildStructuredVisionExampleResponse(SkillExtractionContractParser.Parse(skillInstructions));

    private static string BuildStructuredVisionExampleResponse(SkillExtractionContract skillContract)
    {
        var jsonExample = skillContract.ExampleJson is not null
            ? CreatePlaceholderNode(skillContract.ExampleJson)
            : BuildContractSkeleton(skillContract.RequiredFields);

        var jsonObject = jsonExample as JsonObject ?? new JsonObject();
        EnsureConfidenceExample(jsonObject);

        var response = new JsonObject
        {
            ["summary"] = "Summary based only on visible document evidence.",
            ["tags"] = new JsonArray("document", "extracted"),
            ["json"] = jsonObject
        };

        return response.ToJsonString();
    }

    private static JsonNode? CreatePlaceholderNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
            {
                var placeholderObject = new JsonObject();
                foreach (var property in obj)
                    placeholderObject[property.Key] = CreatePlaceholderNode(property.Value);
                return placeholderObject;
            }

            case JsonArray array:
            {
                if (array.Count == 0)
                    return new JsonArray();

                var placeholderArray = new JsonArray();
                placeholderArray.Add(CreatePlaceholderNode(array[0]));
                return placeholderArray;
            }

            case null:
                return null;

            default:
            {
                using var doc = JsonDocument.Parse(node.ToJsonString());
                return doc.RootElement.ValueKind switch
                {
                    JsonValueKind.String => JsonValue.Create("<visible value>"),
                    JsonValueKind.Number => JsonValue.Create(0),
                    JsonValueKind.True or JsonValueKind.False => JsonValue.Create(false),
                    JsonValueKind.Null => null,
                    _ => null
                };
            }
        }
    }

    private static JsonObject BuildContractSkeleton(IEnumerable<SkillFieldContract> fields)
    {
        var json = new JsonObject();
        foreach (var field in fields)
            json[field.Name] = BuildFieldSkeleton(field);

        return json;
    }

    private static JsonNode? BuildFieldSkeleton(SkillFieldContract field)
    {
        if (field.IsArray)
        {
            if (!field.HasChildren)
                return new JsonArray();

            return new JsonArray(BuildContractSkeleton(field.Children));
        }

        if (field.HasChildren)
            return BuildContractSkeleton(field.Children);

        return null;
    }

    private static void EnsureConfidenceExample(JsonObject jsonObject)
    {
        if (jsonObject.ContainsKey("_confidence"))
            return;

        var confidence = new JsonObject();
        foreach (var property in jsonObject)
        {
            if (string.Equals(property.Key, "_confidence", StringComparison.OrdinalIgnoreCase))
                continue;

            confidence[property.Key] = 0.0;
        }

        jsonObject["_confidence"] = confidence;
    }

    private static bool IsStructuredResultCompleteForSkill(StructuredResult result, string skillInstructions)
        => IsStructuredResultCompleteForSkill(result, SkillExtractionContractParser.Parse(skillInstructions));

    private static bool IsStructuredResultCompleteForSkill(StructuredResult result, SkillExtractionContract skillContract)
    {
        if (string.IsNullOrWhiteSpace(result.Summary) || result.Tags.Count == 0)
            return false;

        if (skillContract.RequiredFields.Count == 0)
            return true;

        var rootNode = TryParseJsonObject(result.Json);
        return rootNode is not null && ValidateRequiredFields(rootNode, skillContract.RequiredFields);
    }

    private static bool IsStructuredResultUsableForSkill(StructuredResult result, string skillInstructions)
        => IsStructuredResultUsableForSkill(result, SkillExtractionContractParser.Parse(skillInstructions), null);

    private static bool IsStructuredResultUsableForSkill(
        StructuredResult result,
        SkillExtractionContract skillContract,
        string? sourceText)
    {
        if (!IsStructuredResultCompleteForSkill(result, skillContract))
            return false;

        var rootNode = TryParseJsonObject(result.Json);
        if (rootNode is null)
            return false;

        return RequiredStringValuesLookGrounded(rootNode, skillContract.RequiredFields, sourceText);
    }

    private static StructuredResult NormalizeStructuredResultForSkill(StructuredResult result, string skillInstructions)
        => NormalizeStructuredResultForSkill(result, SkillExtractionContractParser.Parse(skillInstructions));

    private static StructuredResult NormalizeStructuredResultForSkill(StructuredResult result, SkillExtractionContract skillContract)
    {
        var rootNode = TryParseJsonObject(result.Json);
        if (rootNode is null)
            return result;

        var changed = false;
        var requiredArrayFields = skillContract.RequiredFields.Where(field => field.IsArray).ToList();
        if (requiredArrayFields.Count == 1)
        {
            foreach (var wrapperName in new[] { "Result", "result", "items", "data" })
            {
                if (rootNode[wrapperName] is not JsonArray wrapperArray || rootNode[requiredArrayFields[0].Name] is not null)
                    continue;

                rootNode[requiredArrayFields[0].Name] = CloneJsonNode(wrapperArray);
                rootNode.Remove(wrapperName);
                changed = true;
                break;
            }
        }

        if (rootNode["json"] is JsonObject nestedJson
            && skillContract.RequiredFields.Count > 0
            && !skillContract.RequiredFields.Any(field => rootNode[field.Name] is not null)
            && skillContract.RequiredFields.Any(field => nestedJson[field.Name] is not null))
        {
            result.Json = JsonSerializer.SerializeToElement(nestedJson);
            return result;
        }

        if (!changed)
            return result;

        result.Json = JsonSerializer.SerializeToElement(rootNode);
        return result;
    }

    private static JsonObject? TryParseJsonObject(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
            return null;

        try
        {
            return JsonNode.Parse(json.GetRawText()) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ValidateRequiredFields(JsonObject rootNode, IEnumerable<SkillFieldContract> requiredFields)
    {
        foreach (var field in requiredFields)
        {
            var hasProperty = rootNode.TryGetPropertyValue(field.Name, out var node);
            if (!ValidateRequiredFieldNode(hasProperty, node, field))
                return false;
        }

        return true;
    }

    private static bool ValidateRequiredFieldNode(bool hasProperty, JsonNode? node, SkillFieldContract field)
    {
        if (!hasProperty)
            return false;

        if (field.IsArray)
        {
            if (node is not JsonArray array || array.Count == 0)
                return false;

            if (!field.HasChildren)
                return true;

            return array.All(item => item is JsonObject itemObject && ValidateRequiredFields(itemObject, field.Children));
        }

        if (!field.HasChildren)
            return true;

        return node is JsonObject childObject && ValidateRequiredFields(childObject, field.Children);
    }

    private static bool RequiredStringValuesLookGrounded(
        JsonObject rootNode,
        IEnumerable<SkillFieldContract> requiredFields,
        string? sourceText)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
            return true;

        var requiredStrings = new List<string>();
        foreach (var field in requiredFields)
            CollectRequiredStringLeafValues(rootNode[field.Name], field, requiredStrings);

        var groundedCandidates = requiredStrings
            .Select(value => value.Trim())
            .Where(ShouldCheckGroundingValue)
            .Select(NormalizeGroundingText)
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (groundedCandidates.Count == 0)
            return true;

        var normalizedSource = NormalizeGroundingText(sourceText);
        return groundedCandidates.Any(candidate => normalizedSource.Contains(candidate, StringComparison.Ordinal));
    }

    private static void CollectRequiredStringLeafValues(JsonNode? node, SkillFieldContract field, List<string> values)
    {
        if (node is null)
            return;

        if (field.IsArray)
        {
            if (node is not JsonArray array)
                return;

            foreach (var item in array)
            {
                if (!field.HasChildren)
                {
                    if (TryGetNodeStringValue(item, out var arrayValue))
                        values.Add(arrayValue);

                    continue;
                }

                if (item is not JsonObject itemObject)
                    continue;

                foreach (var child in field.Children)
                    CollectRequiredStringLeafValues(itemObject[child.Name], child, values);
            }

            return;
        }

        if (!field.HasChildren)
        {
            if (TryGetNodeStringValue(node, out var value))
                values.Add(value);
            return;
        }

        if (node is not JsonObject childObject)
            return;

        foreach (var child in field.Children)
            CollectRequiredStringLeafValues(childObject[child.Name], child, values);
    }

    private static bool TryGetNodeStringValue(JsonNode? node, out string value)
    {
        value = string.Empty;
        if (node is not JsonValue jsonValue || !jsonValue.TryGetValue<string>(out var parsedValue))
            return false;

        value = parsedValue;
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool ShouldCheckGroundingValue(string value)
    {
        var normalized = NormalizeGroundingText(value);
        if (normalized.Length < 4)
            return false;

        return normalized is not "unknown"
            and not "other"
            and not "null"
            and not "none"
            and not "true"
            and not "false";
    }

    private static string NormalizeGroundingText(string value)
        => new(value
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());

    private static JsonNode? CloneJsonNode(JsonNode? node)
        => node is null ? null : JsonNode.Parse(node.ToJsonString());

    private static bool HasNestedRepeatedStructures(IEnumerable<SkillFieldContract> fields)
        => fields.Any(field => (field.IsArray && field.HasChildren) || HasNestedRepeatedStructures(field.Children));

    private static Result<StructuredResult> TryExtractStructuredFromTextPattern(
        string cleanText,
        string documentType,
        SkillExtractionContract skillContract)
    {
        var pattern = TryCreateRowBlockPattern(skillContract);
        if (pattern is null)
            return Result.Fail<StructuredResult>("Skill contract does not define a row-block OCR pattern.");

        var lines = cleanText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();

        if (lines.Count < pattern.ValuePaths.Count + 1)
            return Result.Fail<StructuredResult>("OCR text did not contain enough lines for contract-guided row parsing.");

        var rows = new JsonArray();
        for (var index = 0; index < lines.Count;)
        {
            if (LooksLikeNumericOrBlankCell(lines[index]))
            {
                index++;
                continue;
            }

            if (!TryParseRowBlock(lines, index, pattern, out var rowObject, out var consumedLines))
            {
                index++;
                continue;
            }

            rows.Add(rowObject);
            index += consumedLines;
        }

        if (rows.Count == 0)
            return Result.Fail<StructuredResult>("OCR text did not match the row-block pattern defined by the skill contract.");

        var json = new JsonObject();
        foreach (var field in skillContract.RequiredFields)
            json[field.Name] = string.Equals(field.Name, pattern.ArrayFieldName, StringComparison.OrdinalIgnoreCase)
                ? rows
                : CreateMissingContractFieldNode(field);

        return Result.Ok(new StructuredResult
        {
            Summary = BuildContractFallbackSummary(documentType, pattern.ArrayFieldName, rows.Count),
            Tags = BuildContractFallbackTags(documentType, pattern.ArrayFieldName),
            Json = JsonSerializer.SerializeToElement(json)
        });
    }

    private static StructuredRowBlockPattern? TryCreateRowBlockPattern(SkillExtractionContract skillContract)
    {
        var requiredArrayFields = skillContract.RequiredFields.Where(field => field.IsArray && field.HasChildren).ToList();
        if (requiredArrayFields.Count != 1)
            return null;

        var arrayField = requiredArrayFields[0];
        var leafPaths = new List<string[]>();
        foreach (var child in arrayField.Children)
        {
            if (!TryCollectLeafPaths(child, [child.Name], leafPaths))
                return null;
        }

        if (leafPaths.Count < 2)
            return null;

        return new StructuredRowBlockPattern(arrayField.Name, leafPaths[0], leafPaths.Skip(1).ToList());
    }

    private static bool TryCollectLeafPaths(SkillFieldContract field, List<string> prefix, List<string[]> leafPaths)
    {
        if (field.IsArray)
            return false;

        if (!field.HasChildren)
        {
            leafPaths.Add(prefix.ToArray());
            return true;
        }

        foreach (var child in field.Children)
        {
            if (!TryCollectLeafPaths(child, [.. prefix, child.Name], leafPaths))
                return false;
        }

        return true;
    }

    private static bool TryParseRowBlock(
        IReadOnlyList<string> lines,
        int startIndex,
        StructuredRowBlockPattern pattern,
        out JsonObject rowObject,
        out int consumedLines)
    {
        rowObject = new JsonObject();
        consumedLines = 0;

        var label = lines[startIndex].Trim();
        if (string.IsNullOrWhiteSpace(label) || LooksLikeNumericOrBlankCell(label))
            return false;

        SetJsonPathValue(rowObject, pattern.LabelPath, JsonValue.Create(label));

        for (var valueIndex = 0; valueIndex < pattern.ValuePaths.Count; valueIndex++)
        {
            var lineIndex = startIndex + valueIndex + 1;
            if (lineIndex >= lines.Count || !TryParseContractNumericValue(lines[lineIndex], out var valueNode))
                return false;

            SetJsonPathValue(rowObject, pattern.ValuePaths[valueIndex], valueNode);
        }

        consumedLines = pattern.ValuePaths.Count + 1;
        return true;
    }

    private static bool LooksLikeNumericOrBlankCell(string value)
        => TryParseContractNumericValue(value, out _);

    private static bool TryParseContractNumericValue(string rawValue, out JsonNode? valueNode)
    {
        valueNode = null;
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            valueNode = JsonValue.Create(0);
            return true;
        }

        var trimmed = rawValue.Trim();
        if (trimmed is "φ" or "Φ" or "ø" or "Ø" or "∅" or "-" or "–" or "—")
        {
            valueNode = JsonValue.Create(0);
            return true;
        }

        if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("n/a", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("na", StringComparison.OrdinalIgnoreCase))
        {
            valueNode = null;
            return true;
        }

        if (!double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var numericValue))
            return false;

        valueNode = JsonValue.Create(numericValue);
        return true;
    }

    private static void SetJsonPathValue(JsonObject root, IReadOnlyList<string> path, JsonNode? value)
    {
        JsonObject current = root;
        for (var index = 0; index < path.Count - 1; index++)
        {
            if (current[path[index]] is not JsonObject child)
            {
                child = new JsonObject();
                current[path[index]] = child;
            }

            current = child;
        }

        current[path[^1]] = value;
    }

    private static JsonNode? CreateMissingContractFieldNode(SkillFieldContract field)
    {
        if (field.IsArray)
            return new JsonArray();

        if (!field.HasChildren)
            return null;

        var obj = new JsonObject();
        foreach (var child in field.Children)
            obj[child.Name] = CreateMissingContractFieldNode(child);

        return obj;
    }

    private static string BuildContractFallbackSummary(string documentType, string arrayFieldName, int rowCount)
        => string.IsNullOrWhiteSpace(documentType)
            ? $"Structured OCR extraction recovered {rowCount} {HumanizeContractFieldName(arrayFieldName)} rows."
            : $"{documentType} document with {rowCount} extracted {HumanizeContractFieldName(arrayFieldName)} rows recovered from OCR text.";

    private static List<string> BuildContractFallbackTags(string documentType, string arrayFieldName)
    {
        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(documentType))
            tags.Add(documentType.ToLowerInvariant());

        tags.Add(HumanizeContractFieldName(arrayFieldName).Replace(' ', '-'));
        tags.Add("ocr");
        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string HumanizeContractFieldName(string fieldName)
        => fieldName.Replace('_', ' ');

    private sealed record StructuredRowBlockPattern(
        string ArrayFieldName,
        IReadOnlyList<string> LabelPath,
        IReadOnlyList<string[]> ValuePaths);

    /// <summary>
    /// FAQ-specific structured extraction: splits text by page markers, sends each page
    /// to the text model (fast) for Q&A pair extraction, then aggregates into structured JSON.
    /// This replaces the slow vision-based approach and produces StructuredDataJson with qa_pairs.
    /// </summary>
    private async Task<Result<StructuredResult>> ExtractFaqStructuredAsync(FileProcessingState state, CancellationToken ct)
    {
        var cleanText = CleanExtractedText(state.ExtractedText);

        // Split by page markers (PdfContentExtractor inserts "--- Page N ---")
        var pages = SplitByPageMarkers(cleanText);
        _logger.LogInformation("FAQ extraction: {PageCount} pages found for {Type}", pages.Count, state.DocumentType);

        var allQAPairs = new List<Dictionary<string, object>>();
        var failedPages = 0;

        // Process each page with the TEXT model (fast, ~5-10 sec/page vs 2 min with vision)
        for (int i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var pageText = pages[i].Trim();
            if (string.IsNullOrWhiteSpace(pageText) || pageText.Length < 30)
                continue;

            var pageQAPairs = await ExtractPageQAPairsTextAsync(pageText, i + 1, ct);
            if (pageQAPairs is not null)
            {
                allQAPairs.AddRange(pageQAPairs);
            }
            else
            {
                failedPages++;
            }
        }

        _logger.LogInformation("FAQ extraction completed: {Count} Q&A pairs from {Pages} pages ({Failed} failed)",
            allQAPairs.Count, pages.Count, failedPages);

        // Also run the standard extraction for summary/tags (on first 3000 chars to be quick)
        var summaryText = cleanText.Length > 3000 ? cleanText[..3000] : cleanText;

        var skillInstructions = "";
        if (!string.IsNullOrEmpty(state.SkillName))
        {
            var instructions = await _skillRegistry.GetSkillInstructionsAsync(state.SkillName, ct);
            if (instructions is not null)
                skillInstructions = $"\n\nSkill-specific extraction instructions:\n{instructions}";
        }

        var summaryPrompt =
            "You are a document data extraction system.\n" +
            $"Document type: {state.DocumentType}\n" +
            skillInstructions + "\n\n" +
            "The document is a FAQ/Q&A document. Extract ONLY:\n" +
            "1. \"summary\": 2-3 sentences describing what this FAQ document covers.\n" +
            "2. \"tags\": array of 4-8 descriptive tags.\n" +
            "3. \"json\": {} (leave empty, Q&A pairs are handled separately)\n\n" +
            "Respond in the SAME LANGUAGE as the document content.\n" +
            "Respond with ONLY valid JSON:\n" +
            "{\"summary\": \"...\", \"tags\": [\"faq\", ...], \"json\": {}}";

        var summaryResult = await _llm.GenerateJsonAsync<StructuredResult>(summaryPrompt, summaryText, _processingOptions.ExtractionTemperature, ct);

        // Build the structured JSON with qa_pairs
        var structuredJson = new Dictionary<string, object>
        {
            ["document_title"] = $"{state.DocumentType} - {StripTimestampPrefixes(Path.GetFileName(state.FilePath))}",
            ["total_questions"] = allQAPairs.Count,
            ["qa_pairs"] = allQAPairs
        };

        var result = new StructuredResult
        {
            Summary = summaryResult.IsSuccess ? summaryResult.Value.Summary : $"FAQ document with {allQAPairs.Count} questions and answers.",
            Tags = summaryResult.IsSuccess && summaryResult.Value.Tags.Count > 0
                ? summaryResult.Value.Tags
                : ["faq", state.DocumentType.ToLowerInvariant(), "q&a"],
            Json = JsonSerializer.SerializeToElement(structuredJson)
        };

        // Ensure "faq" tag is always present
        if (!result.Tags.Any(t => t.Equals("faq", StringComparison.OrdinalIgnoreCase)))
            result.Tags.Insert(0, "faq");

        return Result.Ok(result);
    }

    /// <summary>
    /// Extract Q&A pairs from a single page's text using the fast text model.
    /// Returns list of {q, a, page} dictionaries.
    /// </summary>
    private async Task<List<Dictionary<string, object>>?> ExtractPageQAPairsTextAsync(
        string pageText, int pageNumber, CancellationToken ct)
    {
        var systemPrompt =
            "You are a Q&A extraction assistant. Extract ALL question-answer pairs from the given text.\n" +
            "Return ONLY valid JSON. No explanation, no markdown, no extra text.\n" +
            "If there are no Q&A pairs on this page, return: {\"pairs\": []}\n\n" +
            "Respond with this exact format:\n" +
            "{\"pairs\": [{\"q\": \"the question text\", \"a\": \"the answer text\"}, ...]}";

        var userPrompt = $"Extract all Q&A pairs from this page ({pageText.Length} chars):\n\n{pageText}";

        try
        {
            var response = await _llm.GenerateAsync(systemPrompt, userPrompt, _processingOptions.ExtractionTemperature * 0.5f, ct);
            if (response.IsFailed)
            {
                _logger.LogWarning("FAQ page {Page} text extraction failed: {Error}",
                    pageNumber, response.Errors.FirstOrDefault()?.Message);
                return null;
            }

            var json = response.Value.Trim();

            // Strip markdown/think tags
            if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase)) json = json[7..];
            else if (json.StartsWith("```")) json = json[3..];
            if (json.EndsWith("```")) json = json[..^3];
            json = json.Trim();
            json = System.Text.RegularExpressions.Regex.Replace(
                json, @"<think>[\s\S]*?</think>", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

            using var doc = JsonDocument.Parse(json);
            var pairs = new List<Dictionary<string, object>>();

            if (doc.RootElement.TryGetProperty("pairs", out var pairsArr) && pairsArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var pair in pairsArr.EnumerateArray())
                {
                    var q = pair.TryGetProperty("q", out var qProp) ? qProp.GetString()?.Trim() : null;
                    var a = pair.TryGetProperty("a", out var aProp) ? aProp.GetString()?.Trim() : null;

                    if (!string.IsNullOrWhiteSpace(q) && !string.IsNullOrWhiteSpace(a))
                    {
                        pairs.Add(new Dictionary<string, object>
                        {
                            ["q"] = q,
                            ["a"] = a,
                            ["page"] = pageNumber
                        });
                    }
                }
            }

            _logger.LogDebug("FAQ page {Page}: extracted {Count} Q&A pairs", pageNumber, pairs.Count);
            return pairs;
        }
        catch (JsonException ex)
        {
            _logger.LogWarning("FAQ page {Page}: JSON parse failed — {Error}", pageNumber, ex.Message);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "FAQ page {Page}: extraction error", pageNumber);
            return null;
        }
    }

    /// <summary>
    /// Split extracted text by "--- Page N ---" markers from PdfContentExtractor.
    /// Returns one string per page. If no markers found, returns the full text as a single page.
    /// </summary>
    internal static List<string> SplitByPageMarkers(string text)
    {
        var pattern = new System.Text.RegularExpressions.Regex(
            @"---\s*Page\s+\d+\s*---",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        var parts = pattern.Split(text);

        // Filter out empty/whitespace-only pages
        var pages = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        // If no page markers found, chunk the text into ~2000 char segments
        if (pages.Count <= 1 && text.Length > 3000)
        {
            pages = [];
            for (int i = 0; i < text.Length; i += 2000)
            {
                var end = Math.Min(i + 2200, text.Length); // slight overlap
                pages.Add(text[i..end]);
            }
        }

        return pages.Count > 0 ? pages : [text];
    }

    private async Task<ProcessedFile> StoreAsync(FileProcessingState state, string filePath, string fileHash, CancellationToken ct)
    {
        var fi = new FileInfo(filePath);

        var processedFile = new ProcessedFile
        {
            OriginalFileName = StripTimestampPrefixes(fi.Name),
            OriginalFilePath = filePath,
            FileCategory = state.FileCategory,
            DocumentType = state.DocumentType,
            DetectedDocumentType = state.DocumentType,
            NeedsReview = state.ClassificationConfidence < 0.5,
            PrimaryTag = state.Tags.FirstOrDefault() ?? "",
            ClassificationConfidence = state.ClassificationConfidence,
            Summary = state.Summary,
            FullExtraction = state.ExtractedText,
            StructuredDataJson = state.StructuredDataJson,
            ConfidenceDataJson = state.ConfidenceDataJson,
            FileSizeBytes = fi.Length,
            FileHash = fileHash,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow,
            ProcessingDuration = DateTime.UtcNow - state.StartedAt,
        };

        // Phase 3: Generate internal search metadata (cross-language synonyms, temporal tags, amount ranges)
        try
        {
            processedFile.InternalSearchMetadataJson = InternalSearchTagGenerator.GenerateMetadataJson(
                processedFile, processedFile.StructuredDataJson);

            // Phase 6: Extract denormalized amount field for direct search
            var amount = InternalSearchTagGenerator.ExtractDecimalFromJson(
                processedFile.StructuredDataJson, "total_amount");
            if (amount.HasValue)
            {
                processedFile.ExtractedTotalAmount = amount.Value;
                // Try to extract currency separately
                try
                {
                    var json = JsonSerializer.Deserialize<JsonElement>(processedFile.StructuredDataJson);
                    if (json.TryGetProperty("currency", out var curr) && curr.ValueKind == JsonValueKind.String)
                        processedFile.ExtractedCurrency = curr.GetString();
                }
                catch { /* ignore */ }
            }

            _logger.LogDebug("Generated internal search metadata for {File}: {Metadata}",
                fi.Name, processedFile.InternalSearchMetadataJson);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Internal search tag generation failed for {File}", fi.Name);
        }

        foreach (var tag in state.Tags.Distinct())
            processedFile.Tags.Add(new FileTag { Name = tag, Source = TagSource.Ai });

        return await _repository.AddAsync(processedFile, ct);
    }

    private async Task EmbedForRagAsync(ProcessedFile file, CancellationToken ct)
    {
        try
        {
            // Clean up any previous embeddings for this file (handles reprocessing)
            await _vectorStore.DeleteByFileIdAsync(file.Id.ToString(), ct);

            // Phase 7.2: For FAQ-like PDF documents, run vision-based Q&A extraction
            // This produces higher quality Q&A pairs from table-structured PDFs than regex
            List<ExtractedQAPair>? visionQAPairs = null;
            if (_processingOptions.EnableVisionQAExtraction
                && file.FileCategory == FileCategory.Pdf
                && IsFaqCandidate(file))
            {
                var originalPath = file.StoredFilePath ?? file.OriginalFilePath;
                if (File.Exists(originalPath))
                {
                    _logger.LogInformation("Running vision Q&A extraction for FAQ document: {File}", file.OriginalFileName);
                    var visionResult = await _visionQAExtractor.ExtractFromPdfAsync(originalPath, ct);
                    if (visionResult.IsSuccess && visionResult.Value.Count > 0)
                    {
                        visionQAPairs = visionResult.Value;
                        _logger.LogInformation("Vision Q&A extraction produced {Count} pairs for {File}",
                            visionQAPairs.Count, file.OriginalFileName);
                    }
                    else if (visionResult.IsFailed)
                    {
                        _logger.LogWarning("Vision Q&A extraction failed for {File}, falling back to text-based chunking: {Error}",
                            file.OriginalFileName, visionResult.Errors.FirstOrDefault()?.Message);
                    }
                }
            }

            // Phase 2: Create hierarchical chunks using document-type-aware chunkers
            var chunks = DocumentChunkers.CreateChunks(file, visionQAPairs);
            var fileIdStr = file.Id.ToString();
            var totalChunks = chunks.Count;
            var embeddedCount = 0;

            _logger.LogDebug("Created {ChunkCount} hierarchical chunks for {File} ({Types})",
                totalChunks, file.OriginalFileName,
                string.Join(", ", chunks.Select(c => c.ChunkType).Distinct()));

            foreach (var chunk in chunks)
            {
                if (!chunk.IsEmbedded)
                    continue;

                var embeddingContent = DocumentChunkers.GetEmbeddingContent(chunk, file);
                var chunkId = chunk.ChunkType == ChunkType.Overview
                    ? fileIdStr  // Overview chunk keeps the file ID for backward compatibility
                    : $"{fileIdStr}_chunk_{chunk.ChunkIndex}";

                var chunkMeta = new Dictionary<string, string>
                {
                    ["fileId"] = fileIdStr,
                    ["fileName"] = file.OriginalFileName,
                    ["documentType"] = file.DocumentType,
                    ["primaryTag"] = file.PrimaryTag,
                    ["chunkIndex"] = chunk.ChunkIndex.ToString(),
                    ["chunkType"] = chunk.ChunkType.ToString(),
                    ["totalChunks"] = totalChunks.ToString()
                };

                var embedding = await _embedding.GenerateEmbeddingAsync(embeddingContent, ct);
                if (embedding.IsFailed)
                {
                    _logger.LogWarning("Embedding failed for {File} chunk {Idx} ({Type}): {Error}",
                        file.OriginalFileName, chunk.ChunkIndex, chunk.ChunkType,
                        embedding.Errors.First().Message);

                    // If the overview fails, abort (no point in embedding children without parent)
                    if (chunk.ChunkType == ChunkType.Overview) return;
                    continue;
                }

                await _vectorStore.UpsertAsync(chunkId, embeddingContent, embedding.Value, chunkMeta, ct);
                embeddedCount++;
            }

            _logger.LogDebug("Embedded {EmbeddedCount}/{TotalChunks} chunks for {File}",
                embeddedCount, totalChunks, file.OriginalFileName);

            // Duplicate detection: search using overview embedding
            try
            {
                var overviewChunk = chunks.FirstOrDefault(c => c.ChunkType == ChunkType.Overview);
                if (overviewChunk != null)
                {
                    var overviewContent = DocumentChunkers.GetEmbeddingContent(overviewChunk, file);
                    var overviewEmbedding = await _embedding.GenerateEmbeddingAsync(overviewContent, ct);
                    if (overviewEmbedding.IsSuccess)
                    {
                        var similar = await _vectorStore.SimilaritySearchAsync(overviewEmbedding.Value, limit: 5, ct: ct);
                        var duplicateCandidate = similar
                            .Where(r => r.Id != fileIdStr && !r.Id.Contains("_chunk_") && r.Score >= 0.92)
                            .OrderByDescending(r => r.Score)
                            .FirstOrDefault();

                        if (duplicateCandidate != null)
                        {
                            file.IsDuplicate = true;
                            file.DuplicateSimilarity = duplicateCandidate.Score;
                            if (Guid.TryParse(duplicateCandidate.Id, out var dupId))
                                file.DuplicateOfId = dupId;

                            _logger.LogInformation("Duplicate detected: {File} is {Sim:P1} similar to {DupId}",
                                file.OriginalFileName, duplicateCandidate.Score, duplicateCandidate.Id);

                            await _repository.UpdateDuplicateInfoAsync(file.Id, file.DuplicateOfId, file.DuplicateSimilarity);
                        }
                    }
                }
            }
            catch (Exception dupEx)
            {
                _logger.LogWarning(dupEx, "Duplicate check failed for {File}", file.OriginalFileName);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "RAG embedding failed for {File}", file.OriginalFileName);
        }
    }

    /// <summary>
    /// Split text into chunks at natural boundaries (double newlines, page breaks, section headers).
    /// Returns empty list if text is too short to warrant chunking.
    /// </summary>
    internal static List<string> ChunkText(string text, int maxChunkChars = 2000, int overlapChars = 200)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length <= maxChunkChars)
            return [];

        var chunks = new List<string>();
        var remaining = text.AsSpan();
        var position = 0;

        while (position < text.Length)
        {
            var end = Math.Min(position + maxChunkChars, text.Length);
            if (end == text.Length)
            {
                // Last chunk — take everything remaining
                var lastChunk = text[position..].Trim();
                if (lastChunk.Length > 100) // Don't add tiny tail fragments
                    chunks.Add(lastChunk);
                break;
            }

            // Find a natural break point near the end of this chunk window
            var breakPoint = FindNaturalBreak(text, position, end);

            var chunk = text[position..breakPoint].Trim();
            if (chunk.Length > 50) // Skip insignificant fragments
                chunks.Add(chunk);

            // Move forward, with overlap for context continuity
            position = Math.Max(position + 1, breakPoint - overlapChars);
        }

        return chunks;
    }

    /// <summary>
    /// Find the best natural break point in text between start and end.
    /// Prefers: page breaks > double newlines > single newlines > sentence ends > word boundaries.
    /// </summary>
    private static int FindNaturalBreak(string text, int start, int end)
    {
        // Search backward from end for the best break point
        var searchStart = Math.Max(start + (end - start) / 2, start + 200); // Don't break too early

        // Priority 1: Page break markers or "---" separators (common in PDF extraction)
        for (var i = end - 1; i >= searchStart; i--)
        {
            if (i + 3 <= text.Length && text[i..(i + 3)] == "---")
                return i;
            if (i + 6 <= text.Length && text[i..(i + 6)] == "Página") // Portuguese page markers
                return i;
            if (i + 4 <= text.Length && text[i..(i + 4)] == "Page")
                return i;
        }

        // Priority 2: Double newlines (paragraph breaks)
        for (var i = end - 1; i >= searchStart; i--)
        {
            if (i + 1 < text.Length && text[i] == '\n' && text[i + 1] == '\n')
                return i;
        }

        // Priority 3: Single newline
        for (var i = end - 1; i >= searchStart; i--)
        {
            if (text[i] == '\n')
                return i + 1; // break after newline
        }

        // Priority 4: Sentence end (. ? !)
        for (var i = end - 1; i >= searchStart; i--)
        {
            if ((text[i] == '.' || text[i] == '?' || text[i] == '!') &&
                i + 1 < text.Length && char.IsWhiteSpace(text[i + 1]))
                return i + 1;
        }

        // Priority 5: Word boundary (space)
        for (var i = end - 1; i >= searchStart; i--)
        {
            if (text[i] == ' ')
                return i + 1;
        }

        // Fallback: hard cut at end
        return end;
    }

    private static void AppendStructuredDataLines(System.Text.StringBuilder sb, JsonElement element,
        string path, ref int lineCount)
    {
        if (lineCount >= 80)
            return;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    var nextPath = string.IsNullOrEmpty(path) ? prop.Name : $"{path}.{prop.Name}";
                    AppendStructuredDataLines(sb, prop.Value, nextPath, ref lineCount);
                    if (lineCount >= 80)
                        return;
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    AppendStructuredDataLines(sb, item, $"{path}[{index}]", ref lineCount);
                    index++;
                    if (lineCount >= 80)
                        return;
                }
                break;

            case JsonValueKind.String:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                var value = element.ToString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    sb.AppendLine($"  {path}: {value}");
                    lineCount++;
                }
                break;
        }
    }

    /// <summary>
    /// Links documents that share common entities (NIF/tax IDs, entity names, invoice numbers).
    /// Finds other documents with matching identifiers and creates bidirectional links.
    /// </summary>
    private async Task LinkRelatedDocumentsAsync(ProcessedFile file, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrEmpty(file.StructuredDataJson) || file.StructuredDataJson == "{}") return;

            var json = JsonSerializer.Deserialize<JsonElement>(file.StructuredDataJson);
            if (json.ValueKind != JsonValueKind.Object) return;

            // Extract identifying fields to search for
            var searchTerms = new List<string>();
            var linkingFields = new[] {
                "entity_nif_tax_id", "seller_nif_tax_id", "buyer_nif_tax_id",
                "customer_nif_tax_id", "entity_name", "vendor_name", "buyer_name",
                "invoice_number", "account_number", "customer_name"
            };

            foreach (var field in linkingFields)
            {
                if (json.TryGetProperty(field, out var val) && val.ValueKind == JsonValueKind.String)
                {
                    var v = val.GetString();
                    if (!string.IsNullOrWhiteSpace(v) && v.Length >= 3)
                        searchTerms.Add(v);
                }
            }

            if (searchTerms.Count == 0) return;

            // Search for matching documents
            var relatedIds = new HashSet<Guid>();
            foreach (var term in searchTerms.Distinct().Take(5))
            {
                var matches = await _repository.SearchAsync(term, ct);
                foreach (var match in matches.Where(m => m.Id != file.Id))
                    relatedIds.Add(match.Id);
            }

            if (relatedIds.Count == 0) return;

            // Store related document links (take top 10)
            var links = relatedIds.Take(10).Select(id => new { id, searchTerms = searchTerms.Distinct().ToList() });
            file.RelatedDocumentsJson = JsonSerializer.Serialize(links);
            var updateResult = await _repository.UpdateAsync(file, ct);
            if (updateResult.IsFailed)
            {
                _logger.LogWarning("Could not persist related document links for {File}: {Error}",
                    file.OriginalFileName, updateResult.Errors.First().Message);
                return;
            }

            _logger.LogInformation("Linked {File} to {Count} related documents", file.OriginalFileName, relatedIds.Count);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Cross-document linking failed for {File}", file.OriginalFileName);
        }
    }

    private async Task<string?> GetOrganizationRuleAsync(FileProcessingState state, CancellationToken ct)
    {
        // Check if structured JSON has entity info that can be used for organization
        try
        {
            if (state.StructuredDataJson != "{}")
            {
                var json = JsonSerializer.Deserialize<JsonElement>(state.StructuredDataJson);
                // Try to build a folder name from entity info: NIF+Name or vendor
                var parts = new List<string>();

                if (json.TryGetProperty("entity_nif_tax_id", out var nif) && !string.IsNullOrWhiteSpace(nif.GetString()))
                    parts.Add(nif.GetString()!);
                if (json.TryGetProperty("entity_name", out var name) && !string.IsNullOrWhiteSpace(name.GetString()))
                    parts.Add(name.GetString()!);
                else if (json.TryGetProperty("vendor", out var vendor) && !string.IsNullOrWhiteSpace(vendor.GetString()))
                    parts.Add(vendor.GetString()!);

                if (parts.Count > 0)
                    return string.Join("_", parts);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to extract organization rule from structured JSON");
        }

        // Check if the skill has organization instructions
        if (!string.IsNullOrEmpty(state.SkillName))
        {
            var instructions = await _skillRegistry.GetSkillInstructionsAsync(state.SkillName, ct);
            if (instructions is not null && instructions.Contains("organize_by:", StringComparison.OrdinalIgnoreCase))
            {
                // Parse a simple "organize_by: entity_name" directive from skill
                var match = System.Text.RegularExpressions.Regex.Match(
                    instructions, @"organize_by:\s*(\w+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success)
                    return match.Groups[1].Value;
            }
        }

        return null;
    }

    /// <summary>
    /// Moves a processed file into an organized folder hierarchy:
    /// {WatchFolder}/_processed/{DocumentType}/{EntityOrPrimaryTag}/
    /// When an organization rule is set (e.g., from entity extraction),
    /// use that for sub-folder instead of the primary tag.
    /// </summary>
    private string? MoveFileToOrganizedFolder(string sourcePath, string docType, List<string> tags, string? organizationRule = null)
    {
        if (!File.Exists(sourcePath)) return null;

        try
        {
            var watcherOptions = GetWatcherOptions();
            // Use the file's parent directory as fallback when SourceFolder is not set
            var watchFolder = !string.IsNullOrEmpty(watcherOptions.SourceFolder)
                ? watcherOptions.SourceFolder
                : Path.GetDirectoryName(sourcePath) ?? ".";

            var processedBase = Path.IsPathRooted(watcherOptions.ProcessedFolder)
                ? watcherOptions.ProcessedFolder
                : Path.Combine(watchFolder, watcherOptions.ProcessedFolder);

            // Build hierarchical path: _processed/{DocumentType}/{EntityOrPrimaryTag}/
            var typeFolder = docType.ToLowerInvariant();

            // Use organization rule (entity NIF+Name) if available, otherwise fall back to primary tag
            var subFolder = !string.IsNullOrWhiteSpace(organizationRule)
                ? organizationRule.ToLowerInvariant().Replace(' ', '-').Replace('/', '-').Replace('\\', '-')
                : tags.FirstOrDefault()?.ToLowerInvariant()
                    ?.Replace(' ', '-')
                    ?.Replace('/', '-')
                    ?.Replace('\\', '-') ?? "general";

            // Sanitize folder name
            var invalidChars = Path.GetInvalidFileNameChars();
            subFolder = new string(subFolder.Where(c => !invalidChars.Contains(c)).ToArray());
            if (string.IsNullOrWhiteSpace(subFolder)) subFolder = "general";

            var destFolder = Path.Combine(processedBase, typeFolder, subFolder);
            Directory.CreateDirectory(destFolder);

            // Timestamp prefix for uniqueness — strip any existing timestamps to prevent accumulation
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var originalName = StripTimestampPrefixes(Path.GetFileNameWithoutExtension(sourcePath));
            var ext = Path.GetExtension(sourcePath);
            var destFileName = $"{timestamp}_{originalName}{ext}";
            var destPath = Path.Combine(destFolder, destFileName);

            // Extra safety: if somehow file exists, add guid fragment
            if (File.Exists(destPath))
                destPath = Path.Combine(destFolder, $"{timestamp}_{Guid.NewGuid().ToString()[..8]}_{originalName}{ext}");

            File.Move(sourcePath, destPath);
            _logger.LogInformation("Moved {File} → {Dest}", Path.GetFileName(sourcePath), destPath);
            return destPath;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to move file to organized folder: {File}", sourcePath);
            return null;
        }
    }

    /// <summary>
    /// Public entry point for moving a file to the _failed folder.
    /// Called by FileWatcherService when pipeline returns Result.Fail (non-exception failures).
    /// </summary>
    public void MoveToFailed(string sourcePath, string? error = null) => MoveFileToFailedFolder(sourcePath, error);

    internal bool ShouldMoveToFailedFolder(string? error, string? filePath)
    {
        if (GetWatcherOptions().KeepFilesInPlace)
            return false;

        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        return string.IsNullOrWhiteSpace(error)
            || !error.StartsWith("Duplicate file:", StringComparison.Ordinal);
    }

    private void MoveFileToFailedFolder(string sourcePath, string? error = null)
    {
        if (!File.Exists(sourcePath)) return;

        try
        {
            var watcherOptions = GetWatcherOptions();
            var watchFolder = !string.IsNullOrEmpty(watcherOptions.SourceFolder)
                ? watcherOptions.SourceFolder
                : Path.GetDirectoryName(sourcePath) ?? ".";

            var failedBase = Path.IsPathRooted(watcherOptions.FailedFolder)
                ? watcherOptions.FailedFolder
                : Path.Combine(watchFolder, watcherOptions.FailedFolder);

            Directory.CreateDirectory(failedBase);

            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var cleanName = StripTimestampPrefixes(Path.GetFileName(sourcePath));
            var destPath = Path.Combine(failedBase, $"{timestamp}_{cleanName}");

            if (File.Exists(destPath))
                destPath = Path.Combine(failedBase, $"{timestamp}_{Guid.NewGuid().ToString()[..8]}_{cleanName}");

            File.Move(sourcePath, destPath);

            if (!string.IsNullOrWhiteSpace(error))
            {
                File.WriteAllText(destPath + ".error.txt",
                    $"Processing failed at: {DateTime.UtcNow:O}{Environment.NewLine}Reason: {error}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to move file to failed folder: {File}", sourcePath);
        }
    }

    private WatcherOptions GetWatcherOptions()
        => _watcherRuntimeState.GetActiveOptions() ?? _watcherOptions;

    /// <summary>
    /// Determines if a document is a candidate for FAQ-style Q&A extraction.
    /// Checks document type, extracted text patterns, and filename heuristics.
    /// </summary>
    private static bool IsFaqCandidate(ProcessedFile file)
        => IsFaqCandidate(file.DocumentType, file.FullExtraction, file.OriginalFileName);

    private static bool IsFaqCandidate(string documentType, string? fullText, string fileName)
    {
        // Direct FAQ classification match
        if (string.Equals(documentType, "FAQ", StringComparison.OrdinalIgnoreCase)
            || string.Equals(documentType, "Manual", StringComparison.OrdinalIgnoreCase)
            || string.Equals(documentType, "Questionnaire", StringComparison.OrdinalIgnoreCase)
            || documentType.Contains("FAQ", StringComparison.OrdinalIgnoreCase))
            return true;

        // Filename heuristic
        var name = Path.GetFileName(fileName);
        if (name.Contains("FAQ", StringComparison.OrdinalIgnoreCase)
            || name.Contains("perguntas", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Q&A", StringComparison.OrdinalIgnoreCase))
            return true;

        // Content heuristic: check if text has Q&A patterns
        if (!string.IsNullOrWhiteSpace(fullText))
        {
            var questionMarks = fullText.Count(c => c == '?');
            var lineCount = fullText.Split('\n').Length;

            // High question mark density suggests Q&A document
            if (lineCount > 10 && questionMarks >= 5 && (double)questionMarks / lineCount > 0.05)
                return true;
        }

        return false;
    }

    internal static string CleanExtractedText(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        // Remove non-printable characters except common whitespace
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '\n' || c == '\r' || c == '\t' || !char.IsControl(c))
                sb.Append(c);
        }

        var result = sb.ToString();

        // Remove barcode/encoded data patterns (long sequences of uppercase letters without spaces/vowels,
        // common in PDF barcodes like DataMatrix, QR text representations, binary-to-text encodings)
        // Pattern: sequences of 30+ chars from [A-Z] without normal word separators
        result = System.Text.RegularExpressions.Regex.Replace(result, @"[A-Z]{30,}", " [BARCODE_DATA] ");

        // Remove long hex/alphanumeric reference strings (e.g., "R7M 620975900163390233000247000024702307047952010008")
        result = System.Text.RegularExpressions.Regex.Replace(result, @"\b[A-Z0-9]{40,}\b", " [REF_CODE] ");

        // Remove long sequences of mixed-case gibberish (encoded data from PDF internal representations)
        // These are typically barcode 2D matrix data embedded in text extraction
        result = System.Text.RegularExpressions.Regex.Replace(result, @"(?:[A-Za-z]{2,}){10,}", match =>
        {
            // Only replace if the match has very low vowel ratio (barcode data, not real words)
            var vowels = match.Value.Count(c => "aeiouAEIOU".Contains(c));
            var ratio = (double)vowels / match.Value.Length;
            return ratio < 0.15 ? " [ENCODED_DATA] " : match.Value;
        });

        // Collapse excessive blank lines (more than 2 in a row)
        result = System.Text.RegularExpressions.Regex.Replace(result, @"\n{4,}", "\n\n\n");

        // Collapse excessive spaces
        result = System.Text.RegularExpressions.Regex.Replace(result, @"[ ]{10,}", "   ");

        // Collapse multiple placeholder markers
        result = System.Text.RegularExpressions.Regex.Replace(result, @"(\[(?:BARCODE_DATA|REF_CODE|ENCODED_DATA)\]\s*){2,}", "[ENCODED_DATA_REMOVED]\n");

        return result.Trim();
    }

    /// <summary>
    /// Strip repeated timestamp prefixes from filenames (e.g., "20260417-220202_20260416-002339_ED_00FAQ.pdf" → "ED_00FAQ.pdf").
    /// These accumulate when files are reprocessed multiple times through the watcher.
    /// </summary>
    internal static string StripTimestampPrefixes(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return fileName;

        // Pattern: one or more "YYYYMMDD-HHMMSS_" prefixes
        var stripped = System.Text.RegularExpressions.Regex.Replace(
            fileName, @"^(\d{8}-\d{6}_)+", "");

        return string.IsNullOrWhiteSpace(stripped) ? fileName : stripped;
    }

    private async Task<string> GenerateFallbackSummaryAsync(string extractedText, string documentType, string filePath, CancellationToken ct)
    {
        try
        {
            var clean = CleanExtractedText(extractedText);
            var truncated = clean.Length > 4000 ? clean[..4000] : clean;

            var systemPrompt =
                "You are a document summarization system. Write a concise 2-4 sentence summary of the document below. " +
                "Include key details like names, dates, amounts, and entities mentioned. " +
                $"The document has been classified as: {documentType}. " +
                "The text may contain OCR artifacts or encoding noise — ignore garbled sections and focus on readable content. " +
                "Respond in the same language as the document. " +
                "Respond ONLY with the summary text — no formatting, no markdown, no prefixes, no emojis.";

            var result = await _llm.GenerateAsync(systemPrompt, truncated, _processingOptions.ExtractionTemperature, ct);
            if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.Value))
            {
                // Strip think tags
                var summary = System.Text.RegularExpressions.Regex.Replace(
                    result.Value, @"<think>[\s\S]*?</think>", "",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                return summary;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Fallback summary generation failed for {File}", Path.GetFileName(filePath));
        }

        // Last resort: use the first ~300 chars of extracted text as summary
        var fallback = CleanExtractedText(extractedText);
        if (fallback.Length > 300) fallback = fallback[..300] + "...";
        return $"[Auto-summary] {fallback}";
    }

    private static async Task<string> ComputeFileHashAsync(string filePath, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static List<string> GenerateDefaultTags(string docType, string filePath, FileCategory category)
    {
        var tags = new List<string>();

        // Add document type as primary tag
        var typeTag = docType.ToLowerInvariant();
        if (!string.Equals(docType, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
            tags.Add(typeTag);

        // Add file category tag
        tags.Add(category.ToString().ToLowerInvariant());

        // Add extension-based tag
        var ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        if (!string.IsNullOrEmpty(ext))
            tags.Add(ext);

        return tags.Distinct().ToList();
    }

    private void NotifyState(FileProcessingState state)
    {
        try { OnStateChanged?.Invoke(state); }
        catch { /* ignore handler errors */ }

        try { _notifications?.NotifyProcessingStateChanged(state); }
        catch { /* ignore handler errors */ }
    }
}

public class ClassificationResult
{
    public string Type { get; set; } = WellKnownDocumentTypes.Unknown;
    public string? DocumentType { get; set; }
    public double Confidence { get; set; }
    public string Reasoning { get; set; } = "";
}

public class StructuredResult
{
    public string Summary { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public JsonElement Json { get; set; }

    /// <summary>
    /// Captures any extra properties the LLM returns outside the expected schema.
    /// When a local model ignores the nested "json" wrapper and returns fields flat
    /// (e.g., {"summary": "...", "tags": [...], "entity_name": "X", "total": 10}),
    /// those extra fields land here so we can rebuild the Json property from them.
    /// </summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

