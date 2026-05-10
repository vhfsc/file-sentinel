using System.Text.Json;
using FileSentinel.Application.Features.FileProcessing.Saga;
using FileSentinel.Application.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Data;

public class ApplicationDbContext : DbContext
{
    public DbSet<ProcessedFile> ProcessedFiles => Set<ProcessedFile>();
    public DbSet<FileTag> FileTags => Set<FileTag>();
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();
    public DbSet<ClassificationCorrection> ClassificationCorrections => Set<ClassificationCorrection>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<FileProcessingSaga> SagaStates => Set<FileProcessingSaga>();

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var tagsConverter = new ValueConverter<List<string>, string>(
            value => SerializeTags(value),
            value => DeserializeTags(value));

        var tagsComparer = new ValueComparer<List<string>>(
            (left, right) => SerializeTags(left) == SerializeTags(right),
            value => SerializeTags(value).GetHashCode(),
            value => CloneTags(value));

        var stepTimingsConverter = new ValueConverter<Dictionary<string, TimeSpan>, string>(
            value => SerializeStepTimings(value),
            value => DeserializeStepTimings(value));

        var stepTimingsComparer = new ValueComparer<Dictionary<string, TimeSpan>>(
            (left, right) => SerializeStepTimings(left) == SerializeStepTimings(right),
            value => SerializeStepTimings(value).GetHashCode(),
            value => CloneStepTimings(value));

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

        modelBuilder.Entity<FileProcessingSaga>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.FilePath).IsRequired().HasMaxLength(1024);
            e.Property(x => x.FileName).HasMaxLength(255);
            e.Property(x => x.FileHash).HasMaxLength(128).HasDefaultValue("").ValueGeneratedNever();
            e.Property(x => x.MimeType).HasMaxLength(256).HasDefaultValue("").ValueGeneratedNever();
            e.Property(x => x.ExtractedText).HasDefaultValue("").ValueGeneratedNever();
            e.Property(x => x.DocumentType).HasMaxLength(100).HasDefaultValue(WellKnownDocumentTypes.Unknown).ValueGeneratedNever();
            e.Property(x => x.SkillName).HasMaxLength(255).HasDefaultValue("").ValueGeneratedNever();
            e.Property(x => x.StructuredDataJson).HasDefaultValue("{}").ValueGeneratedNever();
            e.Property(x => x.ConfidenceDataJson).HasDefaultValue("{}").ValueGeneratedNever();
            e.Property(x => x.Summary).HasDefaultValue("").ValueGeneratedNever();
            e.Property(x => x.ErrorMessage);
            e.Property(x => x.FailedStep).HasMaxLength(100);
            e.Property(x => x.ForceReprocess).HasDefaultValue(false).ValueGeneratedNever();
            e.Property(x => x.Status).HasDefaultValue(ProcessingStatus.Detected).ValueGeneratedNever();

            var tagsProperty = e.Property(x => x.Tags)
                .HasConversion(tagsConverter)
                .HasColumnName("TagsJson")
                .ValueGeneratedNever();
            tagsProperty.Metadata.SetValueComparer(tagsComparer);

            var timingsProperty = e.Property(x => x.StepTimings)
                .HasConversion(stepTimingsConverter)
                .HasColumnName("StepTimingsJson")
                .ValueGeneratedNever();
            timingsProperty.Metadata.SetValueComparer(stepTimingsComparer);

            e.HasIndex(x => x.FilePath);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.DetectedAt);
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

    private static string SerializeTags(List<string>? value)
        => JsonSerializer.Serialize(value ?? new List<string>(), (JsonSerializerOptions?)null);

    private static List<string> DeserializeTags(string value)
        => JsonSerializer.Deserialize<List<string>>(value, (JsonSerializerOptions?)null) ?? new List<string>();

    private static List<string> CloneTags(List<string>? value)
        => value is null ? new List<string>() : value.ToList();

    private static string SerializeStepTimings(Dictionary<string, TimeSpan>? value)
        => JsonSerializer.Serialize(value ?? new Dictionary<string, TimeSpan>(), (JsonSerializerOptions?)null);

    private static Dictionary<string, TimeSpan> DeserializeStepTimings(string value)
        => JsonSerializer.Deserialize<Dictionary<string, TimeSpan>>(value, (JsonSerializerOptions?)null)
           ?? new Dictionary<string, TimeSpan>();

    private static Dictionary<string, TimeSpan> CloneStepTimings(Dictionary<string, TimeSpan>? value)
        => value is null ? new Dictionary<string, TimeSpan>() : value.ToDictionary(x => x.Key, x => x.Value);

}






