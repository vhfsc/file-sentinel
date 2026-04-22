using FileSentinel.Domain;

namespace FileSentinel.Application.Queries;

public static class ProcessedFileQueryExtensions
{
    public static IQueryable<ProcessedFile> WhereCompleted(this IQueryable<ProcessedFile> query)
        => query.Where(f => f.Status == ProcessingStatus.Completed);

    public static IQueryable<ProcessedFile> WhereFailed(this IQueryable<ProcessedFile> query)
        => query.Where(f => f.Status == ProcessingStatus.Failed);

    public static IQueryable<ProcessedFile> WhereDocumentType(this IQueryable<ProcessedFile> query, string documentType)
        => query.Where(f => f.DocumentType == documentType);

    public static IQueryable<ProcessedFile> WhereNeedsReview(this IQueryable<ProcessedFile> query)
        => query.Where(f => f.NeedsReview);

    public static IQueryable<ProcessedFile> WhereSearch(this IQueryable<ProcessedFile> query, string searchTerm)
    {
        var lower = searchTerm.ToLower();
        return query.Where(f =>
            f.OriginalFileName.ToLower().Contains(lower) ||
            f.Summary.ToLower().Contains(lower) ||
            f.Tags.Any(t => t.Name.ToLower().Contains(lower)));
    }

    public static IQueryable<ProcessedFile> OrderByNewest(this IQueryable<ProcessedFile> query)
        => query.OrderByDescending(f => f.DetectedAt);
}
