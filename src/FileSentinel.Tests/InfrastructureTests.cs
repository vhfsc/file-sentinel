using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.VectorStore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FileSentinel.Tests;

public class RepositoryTests
{
    private ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new ApplicationDbContext(options);
        db.Database.EnsureCreated();
        return db;
    }

    [Fact]
    public async Task AddAndRetrieve_ProcessedFile()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Invoice,
            Summary = "A test invoice",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        };
        file.Tags.Add(new FileTag { Name = "finance", Source = TagSource.Ai });

        await repo.AddAsync(file);

        var retrieved = await repo.GetByIdAsync(file.Id);
        retrieved.Should().NotBeNull();
        retrieved!.OriginalFileName.Should().Be("test.pdf");
        retrieved.Tags.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetStats_ReturnsCorrectCounts()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        // Add completed files
        for (int i = 0; i < 3; i++)
        {
            await repo.AddAsync(new ProcessedFile
            {
                OriginalFileName = $"file{i}.pdf",
                OriginalFilePath = $"/docs/file{i}.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = WellKnownDocumentTypes.Invoice,
                Status = ProcessingStatus.Completed,
                ProcessedAt = DateTime.UtcNow
            });
        }

        // Add a failed file
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "bad.pdf",
            OriginalFilePath = "/docs/bad.pdf",
            FileCategory = FileCategory.Pdf,
            Status = ProcessingStatus.Failed
        });

        var stats = await repo.GetStatsAsync();
        stats.TotalProcessed.Should().Be(3);
        stats.Failed.Should().Be(1);
    }

    [Fact]
    public async Task Search_FindsFilesByName()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "invoice_2024.pdf",
            OriginalFilePath = "/docs/invoice_2024.pdf",
            FileCategory = FileCategory.Pdf,
            Summary = "Annual invoice",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "recipe.txt",
            OriginalFilePath = "/docs/recipe.txt",
            FileCategory = FileCategory.Text,
            Summary = "A great recipe",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var results = await repo.SearchAsync("invoice");
        results.Should().HaveCount(1);
        results[0].OriginalFileName.Should().Be("invoice_2024.pdf");
    }
}

public class VectorStoreTests
{
    [Fact]
    public async Task UpsertAndSearch_ReturnsResults()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"test_vectors_{Guid.NewGuid()}.db");
        var options = Options.Create(new StorageOptions { VectorDatabasePath = tempDb });
        var store = new SqliteVectorStore(options, NullLogger<SqliteVectorStore>.Instance);

        var embedding = Enumerable.Range(0, 384).Select(i => (float)i / 384).ToArray();
        await store.UpsertAsync("doc1", "Test document content", embedding,
            new Dictionary<string, string> { ["type"] = "test" });

        var results = await store.SimilaritySearchAsync(embedding, limit: 5, minScore: 0.5);
        results.Should().HaveCount(1);
        results[0].Id.Should().Be("doc1");
        results[0].Score.Should().BeGreaterThan(0.99); // Same vector = ~1.0

        await store.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(tempDb);
    }

    [Fact]
    public async Task Delete_RemovesDocument()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"test_vectors_{Guid.NewGuid()}.db");
        var options = Options.Create(new StorageOptions { VectorDatabasePath = tempDb });
        var store = new SqliteVectorStore(options, NullLogger<SqliteVectorStore>.Instance);

        var embedding = new float[384];
        await store.UpsertAsync("doc1", "Content", embedding);
        await store.DeleteAsync("doc1");

        var results = await store.SimilaritySearchAsync(embedding, limit: 5, minScore: 0.0);
        results.Should().BeEmpty();

        await store.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(tempDb);
    }
}
