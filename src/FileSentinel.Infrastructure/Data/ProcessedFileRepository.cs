using Microsoft.EntityFrameworkCore;
using FluentResults;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Data;

public class ProcessedFileRepository : IProcessedFileRepository
{
    private readonly ApplicationDbContext _db;

    public ProcessedFileRepository(ApplicationDbContext db) => _db = db;

    public async Task<ProcessedFile?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().Include(f => f.Tags).FirstOrDefaultAsync(f => f.Id == id, ct);

    public async Task<ProcessedFile?> GetByHashAsync(string fileHash, CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().WhereCompleted()
            .FirstOrDefaultAsync(f => f.FileHash == fileHash, ct);

    public async Task<IReadOnlyList<TrackedFileSnapshot>> GetTrackedFileSnapshotsAsync(CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().WhereCompleted()
            .Select(file => new TrackedFileSnapshot(
                file.OriginalFilePath,
                file.FileSizeBytes,
                file.ProcessedAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<ProcessedFile>> GetRecentAsync(int count = 50, CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().Include(f => f.Tags)
            .OrderByNewest()
            .Take(count).ToListAsync(ct);

    public async Task<IReadOnlyList<ProcessedFile>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var normalizedQuery = query.Trim();
        var searchTerms = BuildSearchTerms(normalizedQuery);

        var candidates = await _db.ProcessedFiles.AsNoTracking()
            .Include(f => f.Tags)
            .WhereCompleted()
            .ToListAsync(ct);

        return candidates
            .Select(file => new
            {
                File = file,
                Score = CalculateSearchScore(file, normalizedQuery, searchTerms)
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.File.DetectedAt)
            .Take(100)
            .Select(x => x.File)
            .ToList();
    }

    public async Task<IReadOnlyList<ProcessedFile>> GetByTagAsync(string tag, CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().Include(f => f.Tags)
            .Where(f => f.Tags.Any(t => t.Name == tag))
            .OrderByDescending(f => f.DetectedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<ProcessedFile>> GetByTypeAsync(string documentType, CancellationToken ct = default)
        => await _db.ProcessedFiles.AsNoTracking().Include(f => f.Tags)
            .WhereDocumentType(documentType)
            .OrderByNewest().ToListAsync(ct);

    public async Task<IReadOnlyList<ProcessedFile>> FindByFileNameAsync(string fileName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return [];

        var normalized = fileName.Trim();

        // Server-side: exact match or filename contains the search term
        var results = await _db.ProcessedFiles.AsNoTracking()
            .Include(f => f.Tags)
            .WhereCompleted()
            .Where(f => EF.Functions.Like(f.OriginalFileName, normalized)
                      || EF.Functions.Like(f.OriginalFileName, "%" + normalized + "%"))
            .OrderByDescending(f => f.DetectedAt)
            .ToListAsync(ct);

        if (results.Count > 0)
            return results;

        // Fallback: search term contains the DB filename (handles timestamped copies
        // like "20260415-234341_ED_00FAQ_31.01.2022.pdf" matching "ED_00FAQ_31.01.2022.pdf")
        // Must be evaluated client-side since EF can't translate LIKE with column in pattern.
        results = await _db.ProcessedFiles.AsNoTracking()
            .Include(f => f.Tags)
            .WhereCompleted()
            .ToListAsync(ct);

        return results
            .Where(f => normalized.Contains(f.OriginalFileName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.DetectedAt)
            .ToList();
    }

    public async Task<ProcessedFile> AddAsync(ProcessedFile file, CancellationToken ct = default)
    {
        _db.ProcessedFiles.Add(file);
        await _db.SaveChangesAsync(ct);
        return file;
    }

    public async Task<Result> UpdateAsync(ProcessedFile file, CancellationToken ct = default)
    {
        // Fresh tracked fetch — callers use AsNoTracking reads so file is always a detached DTO.
        var tracked = await _db.ProcessedFiles
            .Include(f => f.Tags)
            .FirstOrDefaultAsync(f => f.Id == file.Id, ct);

        if (tracked is null)
            return Result.Fail("File no longer exists. Reload and try again.");

        // Explicitly copy editable fields — avoids SetValues which interacts
        // poorly with ValueGeneratedOnAdd / HasDefaultValue properties on EF Core SQLite
        // (causes the provider to append RETURNING to UPDATE, confusing the rows-affected check).
        tracked.DocumentType = file.DocumentType;
        tracked.Summary = file.Summary;
        tracked.StructuredDataJson = file.StructuredDataJson;
        tracked.ConfidenceDataJson = file.ConfidenceDataJson;
        tracked.ClassificationConfidence = file.ClassificationConfidence;
        tracked.DetectedDocumentType = file.DetectedDocumentType;
        tracked.NeedsReview = file.NeedsReview;
        tracked.PrimaryTag = file.PrimaryTag;
        tracked.CorrectionCount = file.CorrectionCount;
        tracked.CorrectionNotes = file.CorrectionNotes;
        // StoredFilePath: pipeline sets this after file organization; never overwrite with null.
        if (file.StoredFilePath is not null)
            tracked.StoredFilePath = file.StoredFilePath;
        SyncTags(tracked, file.Tags);

        await _db.SaveChangesAsync(ct);
        return Result.Ok();
    }

    public async Task<DashboardStats> GetStatsAsync(CancellationToken ct = default)
    {
        var today = DateTime.UtcNow.Date;
        var total = await _db.ProcessedFiles.WhereCompleted().CountAsync(ct);
        var processedToday = await _db.ProcessedFiles.WhereCompleted()
            .CountAsync(f => f.ProcessedAt >= today, ct);
        var failed = await _db.ProcessedFiles.WhereFailed().CountAsync(ct);
        var inQueue = await _db.ProcessedFiles
            .CountAsync(f => f.Status != ProcessingStatus.Completed && f.Status != ProcessingStatus.Failed, ct);

        var byType = await _db.ProcessedFiles.WhereCompleted()
            .GroupBy(f => f.DocumentType)
            .Select(g => new { Key = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var topTags = await _db.FileTags
            .GroupBy(t => t.Name)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).Take(10)
            .ToDictionaryAsync(x => x.Name, x => x.Count, ct);

        return new DashboardStats(total, processedToday, failed, inQueue, byType, topTags);
    }

    public async Task CorrectClassificationAsync(Guid fileId, string newType, string? notes = null, CancellationToken ct = default)
    {
        var file = await _db.ProcessedFiles.Include(f => f.Tags).FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null) return;

        var correction = new ClassificationCorrection
        {
            ProcessedFileId = fileId,
            OriginalType = file.DocumentType,
            CorrectedType = newType,
            Notes = notes
        };

        file.DocumentType = newType;
        file.CorrectionCount++;
        file.CorrectionNotes = notes;

        // Update the primary tag to match new type
        var newTypeTag = newType.ToLowerInvariant();
        file.PrimaryTag = newTypeTag;

        // Add new type as a tag if not present.
        // Use _db.FileTags.Add() directly — navigation .Add() with a fresh GUID triggers
        // EF Core 10 graph-traversal which infers Modified state (UPDATE) instead of Added
        // (INSERT), causing a spurious DbUpdateConcurrencyException.
        if (!file.Tags.Any(t => t.Name.Equals(newTypeTag, StringComparison.OrdinalIgnoreCase)))
        {
            _db.FileTags.Add(new FileTag { Name = newTypeTag, Source = TagSource.User, ProcessedFileId = fileId });
        }

        _db.ClassificationCorrections.Add(correction);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ClassificationCorrection>> GetCorrectionsAsync(string? type = null, CancellationToken ct = default)
    {
        var query = _db.ClassificationCorrections.Include(c => c.ProcessedFile).AsQueryable();
        if (!string.IsNullOrEmpty(type))
            query = query.Where(c => c.CorrectedType == type);
        return await query.OrderByDescending(c => c.CorrectedAt).Take(50).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ProcessedFile>> GetFailedAsync(CancellationToken ct = default)
        => await _db.ProcessedFiles.Include(f => f.Tags)
            .WhereFailed()
            .OrderByNewest().ToListAsync(ct);

    public async Task DeleteAsync(Guid fileId, CancellationToken ct = default)
    {
        var file = await _db.ProcessedFiles.Include(f => f.Tags).FirstOrDefaultAsync(f => f.Id == fileId, ct);
        if (file is null) return;
        _db.ProcessedFiles.Remove(file);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<ProcessedFile?> GetByPathAsync(string filePath, CancellationToken ct = default)
        => await _db.ProcessedFiles.Include(f => f.Tags)
            .FirstOrDefaultAsync(f => f.OriginalFilePath == filePath, ct);

    public async Task UpdateDuplicateInfoAsync(Guid fileId, Guid? duplicateOfId, double similarity, CancellationToken ct = default)
    {
        var file = await _db.ProcessedFiles.FindAsync([fileId], ct);
        if (file is null) return;
        file.IsDuplicate = true;
        file.DuplicateOfId = duplicateOfId;
        file.DuplicateSimilarity = similarity;
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetAllTagNamesAsync(CancellationToken ct = default)
        => await _db.FileTags.Select(t => t.Name).Distinct().OrderBy(n => n).ToListAsync(ct);

    private void SyncTags(ProcessedFile tracked, IReadOnlyCollection<FileTag> sourceTags)
    {
        // Use DbSet directly so EF Core explicitly marks removals as Deleted and additions
        // as Added. Adding via navigation collection uses graph-traversal which in EF Core 10
        // treats a non-empty GUID as an existing entity (Modified), causing a spurious UPDATE
        // on a row that doesn't exist yet → DbUpdateConcurrencyException.
        _db.FileTags.RemoveRange(tracked.Tags.ToList());

        var newTags = sourceTags
            .Where(t => !string.IsNullOrWhiteSpace(t.Name))
            .GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(t => new FileTag
            {
                Name = t.Name.Trim().ToLowerInvariant(),
                Source = t.Source,
                ProcessedFileId = tracked.Id
            });

        _db.FileTags.AddRange(newTags);
    }

    private static IReadOnlyList<string> BuildSearchTerms(string query)
    {
        var tokens = query
            .Split([' ', '\t', '\r', '\n', ',', '.', ';', ':', '?', '!', '"', '\'', '(', ')', '[', ']', '{', '}', '/', '\\', '|'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(token => token.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(16)
            .ToList();

        return tokens.Count > 0 ? tokens : [query];
    }

    private static int CalculateSearchScore(ProcessedFile file, string query, IReadOnlyList<string> searchTerms)
    {
        var score = 0;

        score += ScoreField(file.OriginalFileName, query, 260, 50, searchTerms);
        score += ScoreField(file.OriginalFilePath, query, 180, 30, searchTerms);
        score += ScoreField(file.DocumentType, query, 180, 35, searchTerms);
        score += ScoreField(file.PrimaryTag, query, 160, 30, searchTerms);
        score += ScoreField(file.Summary, query, 140, 25, searchTerms);
        score += ScoreField(file.StructuredDataJson, query, 240, 45, searchTerms);
        score += ScoreField(file.FullExtraction, query, 90, 15, searchTerms);

        // Phase 6: Score against internal search metadata (cross-language synonyms, temporal tags, etc.)
        score += ScoreField(file.InternalSearchMetadataJson, query, 200, 40, searchTerms);

        foreach (var tag in file.Tags)
            score += ScoreField(tag.Name, query, 160, 30, searchTerms);

        return score;
    }

    private static int ScoreField(string? haystack, string fullQuery, int fullQueryWeight, int termWeight,
        IReadOnlyList<string> searchTerms)
    {
        if (string.IsNullOrWhiteSpace(haystack))
            return 0;

        var score = ContainsIgnoreCase(haystack, fullQuery) ? fullQueryWeight : 0;
        foreach (var term in searchTerms)
        {
            if (ContainsIgnoreCase(haystack, term))
                score += termWeight;
        }

        return score;
    }

    private static bool ContainsIgnoreCase(string haystack, string needle)
        => !string.IsNullOrWhiteSpace(needle)
           && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
}
