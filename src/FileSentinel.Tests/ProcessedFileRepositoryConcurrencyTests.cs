using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Data;

namespace FileSentinel.Tests;

public sealed class ProcessedFileRepositoryConcurrencyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<ApplicationDbContext> _dbOptions;

    public ProcessedFileRepositoryConcurrencyTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var db = CreateDb();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task UpdateAsync_PersistsChanges()
    {
        var seeded = await SeedFileAsync();

        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);
        var file = await repo.GetByIdAsync(seeded.Id);

        file.Should().NotBeNull();
        file!.Summary = "Updated summary";

        var result = await repo.UpdateAsync(file);

        result.IsSuccess.Should().BeTrue();

        using var verifyDb = CreateDb();
        var verifyRepo = new ProcessedFileRepository(verifyDb);
        var updated = await verifyRepo.GetByIdAsync(seeded.Id);
        updated.Should().NotBeNull();
        updated!.Summary.Should().Be("Updated summary");
    }

    [Fact]
    public async Task UpdateAsync_LastWriteWins_WhenCalledSequentially()
    {
        var seeded = await SeedFileAsync();

        // First update
        using (var db1 = CreateDb())
        {
            var repo1 = new ProcessedFileRepository(db1);
            var file1 = await repo1.GetByIdAsync(seeded.Id);
            file1!.Summary = "First update";
            var r1 = await repo1.UpdateAsync(file1);
            r1.IsSuccess.Should().BeTrue();
        }

        // Second update with a stale copy — should still succeed (last-write-wins)
        var stale = await new ProcessedFileRepository(CreateDb()).GetByIdAsync(seeded.Id);
        stale!.Summary = "Second update";

        using var db2 = CreateDb();
        var repo2 = new ProcessedFileRepository(db2);
        var result = await repo2.UpdateAsync(stale);

        result.IsSuccess.Should().BeTrue();

        using var verifyDb = CreateDb();
        var stored = await new ProcessedFileRepository(verifyDb).GetByIdAsync(seeded.Id);
        stored!.Summary.Should().Be("Second update");
    }

    [Fact]
    public async Task UpdateAsync_WhenFileWasDeleted_ReturnsFailedResult()
    {
        var seeded = await SeedFileAsync();

        ProcessedFile deletedFile;
        using (var loadDb = CreateDb())
        {
            var loadRepo = new ProcessedFileRepository(loadDb);
            deletedFile = (await loadRepo.GetByIdAsync(seeded.Id))!;
        }

        using (var deleteDb = CreateDb())
        {
            var deleteRepo = new ProcessedFileRepository(deleteDb);
            await deleteRepo.DeleteAsync(seeded.Id);
        }

        deletedFile.Summary = "Should not save";

        using var updateDb = CreateDb();
        var updateRepo = new ProcessedFileRepository(updateDb);

        var result = await updateRepo.UpdateAsync(deletedFile);

        result.IsFailed.Should().BeTrue();
        result.Errors.Should().ContainSingle(error => error.Message.Contains("no longer exists", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private ApplicationDbContext CreateDb() => new(_dbOptions);

    private async Task<ProcessedFile> SeedFileAsync()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        return await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "invoice.pdf",
            OriginalFilePath = "/docs/invoice.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Invoice,
            Summary = "Original summary",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow,
            Tags =
            [
                new FileTag { Name = "invoice", Source = TagSource.Ai }
            ]
        });
    }
}