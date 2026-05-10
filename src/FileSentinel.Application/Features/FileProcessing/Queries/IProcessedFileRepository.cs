using FluentResults;
using FileSentinel.Domain;

namespace FileSentinel.Application.Queries;

public interface IProcessedFileRepository
{
    Task<ProcessedFile?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<ProcessedFile?> GetByHashAsync(string fileHash, CancellationToken ct = default);
    Task<IReadOnlyList<TrackedFileSnapshot>> GetTrackedFileSnapshotsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> GetRecentAsync(int count = 50, CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> SearchAsync(string query, CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> GetByTagAsync(string tag, CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> GetByTypeAsync(string documentType, CancellationToken ct = default);
    Task<ProcessedFile> AddAsync(ProcessedFile file, CancellationToken ct = default);
    Task<Result> UpdateAsync(ProcessedFile file, CancellationToken ct = default);
    Task<DashboardStats> GetStatsAsync(CancellationToken ct = default);
    Task CorrectClassificationAsync(Guid fileId, string newType, string? notes = null, CancellationToken ct = default);
    Task<IReadOnlyList<ClassificationCorrection>> GetCorrectionsAsync(string? type = null, CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> GetFailedAsync(CancellationToken ct = default);
    Task DeleteAsync(Guid fileId, CancellationToken ct = default);
    Task<ProcessedFile?> GetByPathAsync(string filePath, CancellationToken ct = default);
    Task UpdateDuplicateInfoAsync(Guid fileId, Guid? duplicateOfId, double similarity, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetAllTagNamesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProcessedFile>> FindByFileNameAsync(string fileName, CancellationToken ct = default);
}

public record TrackedFileSnapshot(
    string OriginalFilePath,
    long FileSizeBytes,
    DateTime? ProcessedAt);

public record DashboardStats(
    int TotalProcessed,
    int ProcessedToday,
    int Failed,
    int InQueue,
    Dictionary<string, int> ByDocumentType,
    Dictionary<string, int> TopTags);
