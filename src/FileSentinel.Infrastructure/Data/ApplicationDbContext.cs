using Microsoft.EntityFrameworkCore;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Data;

public class ApplicationDbContext : DbContext
{
    public DbSet<ProcessedFile> ProcessedFiles => Set<ProcessedFile>();
    public DbSet<FileTag> FileTags => Set<FileTag>();
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();
    public DbSet<ClassificationCorrection> ClassificationCorrections => Set<ClassificationCorrection>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessedFile>(e =>
        {
            e.HasKey(p => p.Id);
            e.HasIndex(p => p.OriginalFilePath);
            e.HasIndex(p => p.DocumentType);
            e.Property(p => p.DocumentType).HasMaxLength(100);
            e.HasIndex(p => p.Status);
            e.HasIndex(p => p.DetectedAt);
            e.HasIndex(p => p.FileHash);
            e.Property(p => p.StructuredDataJson).HasDefaultValue("{}").ValueGeneratedNever();
            e.Property(p => p.ConfidenceDataJson).HasDefaultValue("{}").ValueGeneratedNever();
            e.Property(p => p.RelatedDocumentsJson).HasDefaultValue("[]").ValueGeneratedNever();
            e.Property(p => p.InternalSearchMetadataJson).HasDefaultValue("{}").ValueGeneratedNever();
            e.Property(p => p.DetectedDocumentType).HasMaxLength(100).HasDefaultValue(WellKnownDocumentTypes.Unknown).ValueGeneratedNever();
            e.Property(p => p.NeedsReview).HasDefaultValue(false).ValueGeneratedNever();
            e.HasIndex(p => p.IsDuplicate);
            e.HasMany(p => p.Tags).WithOne(t => t.ProcessedFile)
                .HasForeignKey(t => t.ProcessedFileId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Chunks).WithOne(c => c.ParentFile)
                .HasForeignKey(c => c.ParentFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FileTag>(e =>
        {
            e.HasKey(t => t.Id);
            e.HasIndex(t => t.Name);
            e.HasIndex(t => new { t.ProcessedFileId, t.Name }).IsUnique();
        });

        modelBuilder.Entity<ProcessingJob>(e =>
        {
            e.HasKey(j => j.Id);
            e.HasIndex(j => j.ProcessedFileId);
            e.HasIndex(j => j.Status);
        });

        modelBuilder.Entity<DocumentChunk>(e =>
        {
            e.HasKey(c => c.Id);
            e.HasIndex(c => c.ParentFileId);
            e.HasIndex(c => c.ParentChunkId);
            e.HasIndex(c => c.ChunkType);
            e.HasIndex(c => c.IsEmbedded);
            e.HasOne(c => c.ParentChunk).WithMany(c => c.ChildChunks)
                .HasForeignKey(c => c.ParentChunkId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ClassificationCorrection>(e =>
        {
            e.HasKey(c => c.Id);
            e.HasIndex(c => c.ProcessedFileId);
            e.HasIndex(c => c.CorrectedType);
            e.Property(c => c.OriginalType).HasMaxLength(100);
            e.Property(c => c.CorrectedType).HasMaxLength(100);
            e.HasOne(c => c.ProcessedFile).WithMany()
                .HasForeignKey(c => c.ProcessedFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

}
