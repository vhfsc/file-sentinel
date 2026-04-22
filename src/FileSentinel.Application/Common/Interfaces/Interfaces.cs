using FluentResults;
using FileSentinel.Domain;

namespace FileSentinel.Application.Interfaces;

public interface ILlmService
{
    Task<Result<string>> GenerateAsync(
        string systemPrompt, string userPrompt,
        float temperature = 0.7f, CancellationToken ct = default);

    Task<Result<T>> GenerateJsonAsync<T>(
        string systemPrompt, string userPrompt,
        float temperature = 0.3f, CancellationToken ct = default) where T : class;

    Task<Result<string>> GenerateWithVisionAsync(
        string systemPrompt, string userPrompt, byte[] imageBytes,
        string mimeType = "image/jpeg", float temperature = 0.3f,
        CancellationToken ct = default);
}

public interface IEmbeddingService
{
    Task<Result<float[]>> GenerateEmbeddingAsync(string text, CancellationToken ct = default);
}

public interface IVectorStore
{
    Task UpsertAsync(string id, string content, float[] embedding,
        Dictionary<string, string>? metadata = null, CancellationToken ct = default);

    Task<IReadOnlyList<VectorSearchResult>> SimilaritySearchAsync(
        float[] queryEmbedding, int limit = 10, double minScore = 0.3,
        CancellationToken ct = default);

    Task DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Delete all vector entries whose metadata contains a matching fileId.
    /// Used to clean up multi-chunk embeddings when a file is reprocessed.
    /// </summary>
    Task DeleteByFileIdAsync(string fileId, CancellationToken ct = default);
}

public record VectorSearchResult(string Id, double Score, string Content, Dictionary<string, string> Metadata);

public interface ISkillRegistry
{
    string? GetSkillNameForDocumentType(string documentType);
    Task<string?> GetSkillInstructionsAsync(string skillName, CancellationToken ct = default);
    IReadOnlyList<string> GetLoadedSkillNames();

    /// <summary>
    /// Get the full skill file content including YAML frontmatter and body.
    /// Returns null if the skill file is not available.
    /// </summary>
    Task<string?> GetSkillFileContentsAsync(string skillName, CancellationToken ct = default);

    /// <summary>
    /// Get all skill names including disabled ones (for UI display).
    /// </summary>
    IReadOnlyList<string> GetAllSkillNames();

    /// <summary>
    /// Check if a skill is currently disabled.
    /// </summary>
    bool IsSkillDisabled(string skillName);

    /// <summary>
    /// Get a skill's description and document types for display.
    /// </summary>
    (string Description, IReadOnlyList<string> DocumentTypes) GetSkillInfo(string skillName);

    /// <summary>
    /// Save or update a skill file on disk. Used by skill learning and skill creation features.
    /// </summary>
    Task SaveSkillAsync(string fileName, string content, CancellationToken ct = default);
}

public interface IFileTypeDetector
{
    Task<(FileCategory Category, string MimeType)> DetectAsync(string filePath, CancellationToken ct = default);
}

public interface IContentExtractor
{
    FileCategory SupportedCategory { get; }
    Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default);
}

public interface ISystemLoadMonitor
{
    bool ForceProcessing { get; set; }
    Task<bool> IsSystemBusyAsync(CancellationToken ct = default);
}

public interface ILlmProviderFactory
{
    ILlmService CreateLlmService();
    IEmbeddingService CreateEmbeddingService();
    Task<Result<string>> TestConnectionAsync(CancellationToken ct = default);
    Task<Result<string>> TestConnectionAsync(string url, string model, CancellationToken ct = default);
    Task<Result<IReadOnlyList<string>>> ListModelsAsync(CancellationToken ct = default);
    Task<Result<IReadOnlyList<string>>> ListModelsAsync(string url, CancellationToken ct = default);
}

