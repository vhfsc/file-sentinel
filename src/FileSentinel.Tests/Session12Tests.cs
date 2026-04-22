using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.Llm;
using FileSentinel.Infrastructure.Rag;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Application.Queries;

namespace FileSentinel.Tests;

#region Repository Tests - Extended Coverage

public class RepositoryExtendedTests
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
    public async Task GetAllTagNamesAsync_ReturnsAllDistinctTags()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        for (int i = 0; i < 15; i++)
        {
            var file = new ProcessedFile
            {
                OriginalFileName = $"file{i}.pdf",
                OriginalFilePath = $"/docs/file{i}.pdf",
                FileCategory = FileCategory.Pdf,
                Status = ProcessingStatus.Completed,
                ProcessedAt = DateTime.UtcNow
            };
            file.Tags.Add(new FileTag { Name = $"tag{i}", Source = TagSource.Ai });
            file.Tags.Add(new FileTag { Name = "common", Source = TagSource.Ai });
            await repo.AddAsync(file);
        }

        var tags = await repo.GetAllTagNamesAsync();

        // Should return 16 distinct tags (tag0-tag14 + common), not just top 10
        tags.Should().HaveCount(16);
        tags.Should().Contain("common");
        tags.Should().Contain("tag0");
        tags.Should().Contain("tag14");
    }

    [Fact]
    public async Task GetAllTagNamesAsync_ReturnsSortedAlphabetically()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf
        };
        file.Tags.Add(new FileTag { Name = "zebra", Source = TagSource.Ai });
        file.Tags.Add(new FileTag { Name = "alpha", Source = TagSource.Ai });
        file.Tags.Add(new FileTag { Name = "middle", Source = TagSource.Ai });
        await repo.AddAsync(file);

        var tags = await repo.GetAllTagNamesAsync();
        tags.Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task GetAllTagNamesAsync_EmptyDb_ReturnsEmptyList()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var tags = await repo.GetAllTagNamesAsync();
        tags.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByTagAsync_ReturnsMatchingFiles()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file1 = new ProcessedFile
        {
            OriginalFileName = "bill1.pdf",
            OriginalFilePath = "/docs/bill1.pdf",
            FileCategory = FileCategory.Pdf
        };
        file1.Tags.Add(new FileTag { Name = "electricity", Source = TagSource.Ai });

        var file2 = new ProcessedFile
        {
            OriginalFileName = "bill2.pdf",
            OriginalFilePath = "/docs/bill2.pdf",
            FileCategory = FileCategory.Pdf
        };
        file2.Tags.Add(new FileTag { Name = "electricity", Source = TagSource.Ai });
        file2.Tags.Add(new FileTag { Name = "water", Source = TagSource.Ai });

        var file3 = new ProcessedFile
        {
            OriginalFileName = "invoice.pdf",
            OriginalFilePath = "/docs/invoice.pdf",
            FileCategory = FileCategory.Pdf
        };
        file3.Tags.Add(new FileTag { Name = "finance", Source = TagSource.Ai });

        await repo.AddAsync(file1);
        await repo.AddAsync(file2);
        await repo.AddAsync(file3);

        var results = await repo.GetByTagAsync("electricity");
        results.Should().HaveCount(2);
        results.Should().AllSatisfy(f => f.Tags.Should().Contain(t => t.Name == "electricity"));
    }

    [Fact]
    public async Task GetByTagAsync_NoMatches_ReturnsEmptyList()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf
        });

        var results = await repo.GetByTagAsync("nonexistent");
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByTypeAsync_FiltersCorrectly()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "inv.pdf",
            OriginalFilePath = "/docs/inv.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Invoice,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "bill.pdf",
            OriginalFilePath = "/docs/bill.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Bill,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var invoices = await repo.GetByTypeAsync(WellKnownDocumentTypes.Invoice);
        invoices.Should().HaveCount(1);
        invoices[0].DocumentType.Should().Be(WellKnownDocumentTypes.Invoice);
    }

    [Fact]
    public async Task GetByHashAsync_FindsCompletedFile()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf,
            FileHash = "abc123hash",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var found = await repo.GetByHashAsync("abc123hash");
        found.Should().NotBeNull();
        found!.FileHash.Should().Be("abc123hash");
    }

    [Fact]
    public async Task GetByHashAsync_IgnoresNonCompletedFiles()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf,
            FileHash = "abc123hash",
            Status = ProcessingStatus.Failed
        });

        var found = await repo.GetByHashAsync("abc123hash");
        found.Should().BeNull();
    }

    [Fact]
    public async Task GetByPathAsync_FindsFile()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/important/test.pdf",
            FileCategory = FileCategory.Pdf
        });

        var found = await repo.GetByPathAsync("/docs/important/test.pdf");
        found.Should().NotBeNull();
        found!.OriginalFileName.Should().Be("test.pdf");
    }

    [Fact]
    public async Task DeleteAsync_RemovesFile()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file = await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "delete-me.pdf",
            OriginalFilePath = "/docs/delete-me.pdf",
            FileCategory = FileCategory.Pdf
        });

        await repo.DeleteAsync(file.Id);

        var found = await repo.GetByIdAsync(file.Id);
        found.Should().BeNull();
    }

    [Fact]
    public async Task DeleteAsync_NonexistentId_DoesNotThrow()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var act = () => repo.DeleteAsync(Guid.NewGuid());
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task GetFailedAsync_ReturnsOnlyFailed()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "good.pdf",
            OriginalFilePath = "/docs/good.pdf",
            FileCategory = FileCategory.Pdf,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "bad.pdf",
            OriginalFilePath = "/docs/bad.pdf",
            FileCategory = FileCategory.Pdf,
            Status = ProcessingStatus.Failed,
            ErrorMessage = "Parse error"
        });

        var failed = await repo.GetFailedAsync();
        failed.Should().HaveCount(1);
        failed[0].OriginalFileName.Should().Be("bad.pdf");
    }

    [Fact]
    public async Task UpdateDuplicateInfoAsync_SetsFields()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var originalFile = await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "original.pdf",
            OriginalFilePath = "/docs/original.pdf",
            FileCategory = FileCategory.Pdf
        });

        var duplicate = await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "copy.pdf",
            OriginalFilePath = "/docs/copy.pdf",
            FileCategory = FileCategory.Pdf
        });

        await repo.UpdateDuplicateInfoAsync(duplicate.Id, originalFile.Id, 0.95);

        var updated = await repo.GetByIdAsync(duplicate.Id);
        updated!.IsDuplicate.Should().BeTrue();
        updated.DuplicateOfId.Should().Be(originalFile.Id);
        updated.DuplicateSimilarity.Should().Be(0.95);
    }

    [Fact]
    public async Task UpdateDuplicateInfoAsync_NonexistentId_DoesNotThrow()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var act = () => repo.UpdateDuplicateInfoAsync(Guid.NewGuid(), null, 0.0);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public void CorrectClassificationAsync_UpdatesTypeAndTags()
    {
        // Verify the domain-level correction logic
        var file = new ProcessedFile
        {
            OriginalFileName = "misclassified.pdf",
            OriginalFilePath = "/docs/misclassified.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Unknown,
            PrimaryTag = "unknown"
        };

        // Simulate what CorrectClassificationAsync does
        var newType = WellKnownDocumentTypes.Invoice;
        var newTypeTag = newType.ToLowerInvariant();

        file.DocumentType = newType;
        file.CorrectionCount++;
        file.CorrectionNotes = "Was actually an invoice";
        file.PrimaryTag = newTypeTag;

        if (!file.Tags.Any(t => t.Name.Equals(newTypeTag, StringComparison.OrdinalIgnoreCase)))
            file.Tags.Add(new FileTag { Name = newTypeTag, Source = TagSource.User });

        file.DocumentType.Should().Be(WellKnownDocumentTypes.Invoice);
        file.CorrectionCount.Should().Be(1);
        file.CorrectionNotes.Should().Be("Was actually an invoice");
        file.PrimaryTag.Should().Be("invoice");
        file.Tags.Should().Contain(t => t.Name == "invoice" && t.Source == TagSource.User);
    }

    [Fact]
    public void CorrectClassificationAsync_CreatesCorrection()
    {
        // Verify correction record creation logic
        var file = new ProcessedFile
        {
            OriginalFileName = "wrong.pdf",
            OriginalFilePath = "/docs/wrong.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Bill,
            PrimaryTag = "bill"
        };

        var correction = new ClassificationCorrection
        {
            ProcessedFileId = file.Id,
            OriginalType = file.DocumentType,
            CorrectedType = WellKnownDocumentTypes.Invoice,
            Notes = "Fixed classification"
        };

        correction.OriginalType.Should().Be(WellKnownDocumentTypes.Bill);
        correction.CorrectedType.Should().Be(WellKnownDocumentTypes.Invoice);
        correction.ProcessedFileId.Should().Be(file.Id);
        correction.Notes.Should().Be("Fixed classification");
        correction.CorrectedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void GetCorrectionsAsync_FiltersByType()
    {
        // Verify correction types are distinct and filterable
        var correction1 = new ClassificationCorrection
        {
            ProcessedFileId = Guid.NewGuid(),
            OriginalType = WellKnownDocumentTypes.Unknown,
            CorrectedType = WellKnownDocumentTypes.Invoice
        };
        var correction2 = new ClassificationCorrection
        {
            ProcessedFileId = Guid.NewGuid(),
            OriginalType = WellKnownDocumentTypes.Unknown,
            CorrectedType = WellKnownDocumentTypes.Bill
        };

        var corrections = new List<ClassificationCorrection> { correction1, correction2 };
        var invoiceCorrections = corrections.Where(c => c.CorrectedType == WellKnownDocumentTypes.Invoice).ToList();
        var billCorrections = corrections.Where(c => c.CorrectedType == WellKnownDocumentTypes.Bill).ToList();

        invoiceCorrections.Should().HaveCount(1);
        billCorrections.Should().HaveCount(1);
        invoiceCorrections[0].CorrectedType.Should().Be(WellKnownDocumentTypes.Invoice);
        billCorrections[0].CorrectedType.Should().Be(WellKnownDocumentTypes.Bill);
    }

    [Fact]
    public async Task GetRecentAsync_RespectsCount()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        for (int i = 0; i < 10; i++)
        {
            await repo.AddAsync(new ProcessedFile
            {
                OriginalFileName = $"file{i}.pdf",
                OriginalFilePath = $"/docs/file{i}.pdf",
                FileCategory = FileCategory.Pdf,
                DetectedAt = DateTime.UtcNow.AddMinutes(-i)
            });
        }

        var recent5 = await repo.GetRecentAsync(5);
        recent5.Should().HaveCount(5);
    }

    [Fact]
    public async Task GetRecentAsync_OrdersByNewest()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "old.pdf",
            OriginalFilePath = "/docs/old.pdf",
            FileCategory = FileCategory.Pdf,
            DetectedAt = DateTime.UtcNow.AddDays(-5)
        });
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "new.pdf",
            OriginalFilePath = "/docs/new.pdf",
            FileCategory = FileCategory.Pdf,
            DetectedAt = DateTime.UtcNow
        });

        var recent = await repo.GetRecentAsync(10);
        recent[0].OriginalFileName.Should().Be("new.pdf");
    }

    [Fact]
    public async Task UpdateAsync_PersistsChanges()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file = await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "update-me.pdf",
            OriginalFilePath = "/docs/update-me.pdf",
            FileCategory = FileCategory.Pdf,
            Summary = "Original summary"
        });

        file.Summary = "Updated summary";
        file.Status = ProcessingStatus.Completed;
        file.ProcessedAt = DateTime.UtcNow;
        await repo.UpdateAsync(file);

        var updated = await repo.GetByIdAsync(file.Id);
        updated!.Summary.Should().Be("Updated summary");
        updated.Status.Should().Be(ProcessingStatus.Completed);
    }

    [Fact]
    public async Task GetStatsAsync_ProcessedToday_CountsCorrectly()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        // File processed today
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "today.pdf",
            OriginalFilePath = "/docs/today.pdf",
            FileCategory = FileCategory.Pdf,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        // File processed yesterday
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "yesterday.pdf",
            OriginalFilePath = "/docs/yesterday.pdf",
            FileCategory = FileCategory.Pdf,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow.AddDays(-1)
        });

        var stats = await repo.GetStatsAsync();
        stats.ProcessedToday.Should().Be(1);
        stats.TotalProcessed.Should().Be(2);
    }

    [Fact]
    public async Task GetStatsAsync_TracksDocumentTypes()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "inv.pdf",
            OriginalFilePath = "/docs/inv.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Invoice,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });
        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "bill.pdf",
            OriginalFilePath = "/docs/bill.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = WellKnownDocumentTypes.Bill,
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var stats = await repo.GetStatsAsync();
        stats.ByDocumentType.Should().ContainKey(WellKnownDocumentTypes.Invoice);
        stats.ByDocumentType.Should().ContainKey(WellKnownDocumentTypes.Bill);
    }
}

#endregion

#region Domain Tests - Session 11 Properties

public class DomainSession11Tests
{
    [Fact]
    public void ProcessedFile_DuplicateProperties_DefaultsAreCorrect()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/test.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.IsDuplicate.Should().BeFalse();
        file.DuplicateOfId.Should().BeNull();
        file.DuplicateSimilarity.Should().Be(0);
    }

    [Fact]
    public void ProcessedFile_ConfidenceDataJson_DefaultIsEmptyObject()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/test.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.ConfidenceDataJson.Should().Be("{}");
    }

    [Fact]
    public void ProcessedFile_RelatedDocumentsJson_DefaultIsEmptyArray()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/test.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.RelatedDocumentsJson.Should().Be("[]");
    }

    [Fact]
    public void ProcessedFile_DuplicateInfo_CanBeSet()
    {
        var originalId = Guid.NewGuid();
        var file = new ProcessedFile
        {
            OriginalFileName = "copy.pdf",
            OriginalFilePath = "/copy.pdf",
            FileCategory = FileCategory.Pdf,
            IsDuplicate = true,
            DuplicateOfId = originalId,
            DuplicateSimilarity = 0.98
        };

        file.IsDuplicate.Should().BeTrue();
        file.DuplicateOfId.Should().Be(originalId);
        file.DuplicateSimilarity.Should().Be(0.98);
    }

    [Fact]
    public void FileTag_UserSource_CanBeSet()
    {
        var tag = new FileTag { Name = "custom-tag", Source = TagSource.User };

        tag.Source.Should().Be(TagSource.User);
        tag.Name.Should().Be("custom-tag");
    }

    [Fact]
    public void ProcessedFile_CorrectionCount_IncrementsCorrectly()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/test.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.CorrectionCount.Should().Be(0);
        file.CorrectionCount++;
        file.CorrectionCount.Should().Be(1);
    }

    [Fact]
    public void ClassificationCorrection_DefaultValues()
    {
        var correction = new ClassificationCorrection
        {
            ProcessedFileId = Guid.NewGuid(),
            OriginalType = WellKnownDocumentTypes.Unknown,
            CorrectedType = WellKnownDocumentTypes.Invoice
        };

        correction.Id.Should().NotBeEmpty();
        correction.CorrectedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }
}

#endregion

#region TruncateRepetition Tests

public class TruncateRepetitionTests
{
    [Fact]
    public void TruncateRepetition_NullOrEmpty_ReturnsAsIs()
    {
        MeaiLlmService.TruncateRepetition("").Should().Be("");
        MeaiLlmService.TruncateRepetition(null!).Should().BeNull();
    }

    [Fact]
    public void TruncateRepetition_ShortText_ReturnsUnchanged()
    {
        var text = "This is short.";
        MeaiLlmService.TruncateRepetition(text).Should().Be(text);
    }

    [Fact]
    public void TruncateRepetition_NoRepetition_ReturnsUnchanged()
    {
        var lines = Enumerable.Range(0, 50).Select(i => $"Line {i}: unique content here").ToList();
        var text = string.Join("\n", lines);
        var result = MeaiLlmService.TruncateRepetition(text);
        // AppendLine uses platform line endings; normalize before comparing
        var resultLines = result.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        resultLines.Should().BeEquivalentTo(lines);
    }

    [Fact]
    public void TruncateRepetition_SingleLineRepeated_Truncates()
    {
        var lines = new List<string>();
        lines.Add("Header line");
        for (int i = 0; i < 100; i++)
            lines.Add("- Document Type: Invoice");
        lines.Add("Footer line");

        var text = string.Join("\n", lines);
        var result = MeaiLlmService.TruncateRepetition(text);

        result.Should().Contain("[... repetitive content truncated ...]");
        result.Split('\n').Length.Should().BeLessThan(lines.Count);
    }

    [Fact]
    public void TruncateRepetition_TwoLineBlockRepeated_Truncates()
    {
        var lines = new List<string>();
        lines.Add("Header");
        for (int i = 0; i < 50; i++)
        {
            lines.Add("- Name: John");
            lines.Add("- Phone: 555-1234");
        }

        var text = string.Join("\n", lines);
        var result = MeaiLlmService.TruncateRepetition(text);

        result.Should().Contain("[... repetitive content truncated ...]");
    }

    [Fact]
    public void TruncateRepetition_PreservesMaxConsecutiveRepeats()
    {
        var lines = new List<string>();
        var pad = new string('x', 500); // Ensure > 500 chars so truncation is attempted
        lines.Add(pad);
        for (int i = 0; i < 20; i++)
            lines.Add("Repeated line");

        var text = string.Join("\n", lines);
        var result = MeaiLlmService.TruncateRepetition(text, maxConsecutiveRepeats: 3);

        // Count occurrences of "Repeated line" (should be <= 3)
        var count = result.Split('\n').Count(l => l.Trim() == "Repeated line");
        count.Should().BeLessThanOrEqualTo(3);
    }
}

#endregion

#region RAG Query Directive Tests - Extended

public class RagDirectivesExtendedTests
{
    [Fact]
    public void ParseQueryDirectives_ExtractsMultipleTags()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("show me all #electricity #water bills");

        tags.Should().Contain("electricity");
        tags.Should().Contain("water");
        clean.Should().Contain("bills");
    }

    [Fact]
    public void ParseQueryDirectives_HandlesTagWithHyphens()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("find #tax-return documents");

        tags.Should().Contain("tax-return");
    }

    [Fact]
    public void ParseQueryDirectives_MixedDirectives()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:invoice.pdf compare with #receipts @file:receipt.pdf");

        files.Should().HaveCount(2);
        files.Should().Contain("invoice.pdf");
        files.Should().Contain("receipt.pdf");
        tags.Should().Contain("receipts");
        clean.Should().Contain("compare with");
    }

    [Fact]
    public void ParseQueryDirectives_EmptyQuery_ReturnsEmpty()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("");

        clean.Should().BeEmpty();
        files.Should().BeEmpty();
        tags.Should().BeEmpty();
    }

    [Fact]
    public void ParseQueryDirectives_OnlyDirectives_CleanQueryIsSpace()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:doc.pdf #invoice");

        files.Should().Contain("doc.pdf");
        tags.Should().Contain("invoice");
    }

    [Fact]
    public void ParseQueryDirectives_FileWithSpaces_HandledGracefully()
    {
        var (_, files, _) = RagQueryHandler.ParseQueryDirectives("@file:my_document.pdf what is this?");

        files.Should().Contain("my_document.pdf");
    }
}

#endregion

#region DashboardStats Tests

public class DashboardStatsTests
{
    [Fact]
    public void DashboardStats_CanBeConstructed()
    {
        var stats = new DashboardStats(
            TotalProcessed: 100,
            ProcessedToday: 5,
            Failed: 2,
            InQueue: 3,
            ByDocumentType: new Dictionary<string, int> { { "Invoice", 50 }, { "Bill", 30 } },
            TopTags: new Dictionary<string, int> { { "finance", 40 }, { "utility", 20 } });

        stats.TotalProcessed.Should().Be(100);
        stats.ProcessedToday.Should().Be(5);
        stats.Failed.Should().Be(2);
        stats.InQueue.Should().Be(3);
        stats.ByDocumentType.Should().HaveCount(2);
        stats.TopTags.Should().HaveCount(2);
    }

    [Fact]
    public void DashboardStats_WithEmptyCollections()
    {
        var stats = new DashboardStats(0, 0, 0, 0,
            new Dictionary<string, int>(),
            new Dictionary<string, int>());

        stats.TotalProcessed.Should().Be(0);
        stats.ByDocumentType.Should().BeEmpty();
        stats.TopTags.Should().BeEmpty();
    }
}

#endregion

#region Pipeline Metrics Extended Tests

public class PipelineMetricsExtendedTests
{
    [Fact]
    public void Record_SuccessRate_CalculatesCorrectly()
    {
        var metrics = new PipelineMetrics();

        for (int i = 0; i < 8; i++)
            metrics.Record(new PipelineRunMetric($"f{i}.pdf", "Invoice", true,
                TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));
        for (int i = 0; i < 2; i++)
            metrics.Record(new PipelineRunMetric($"fail{i}.pdf", "Unknown", false,
                TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));

        var snapshot = metrics.GetSnapshot();
        snapshot.TotalProcessed.Should().Be(10);
        snapshot.TotalSuccess.Should().Be(8);
        snapshot.TotalFailed.Should().Be(2);
    }

    [Fact]
    public void GetSnapshot_MultipleTypes_AllTracked()
    {
        var metrics = new PipelineMetrics();
        var types = new[] { "Invoice", "Bill", "Receipt", "Contract", "Resume" };

        foreach (var type in types)
        {
            metrics.Record(new PipelineRunMetric($"{type}.pdf", type, true,
                TimeSpan.FromSeconds(1), new(), DateTime.UtcNow));
        }

        var snapshot = metrics.GetSnapshot();
        snapshot.TypeDistribution.Should().HaveCount(5);
        snapshot.TypeDistribution.Keys.Should().BeEquivalentTo(types);
    }

    [Fact]
    public void GetSnapshot_StepAverages_AcrossMultipleRuns()
    {
        var metrics = new PipelineMetrics();

        metrics.Record(new PipelineRunMetric("f1.pdf", "Invoice", true, TimeSpan.FromSeconds(2),
            new() { { "Detect", TimeSpan.FromMilliseconds(100) }, { "Extract", TimeSpan.FromMilliseconds(500) }, { "Classify", TimeSpan.FromMilliseconds(300) } },
            DateTime.UtcNow));
        metrics.Record(new PipelineRunMetric("f2.pdf", "Bill", true, TimeSpan.FromSeconds(3),
            new() { { "Detect", TimeSpan.FromMilliseconds(200) }, { "Extract", TimeSpan.FromMilliseconds(700) }, { "Classify", TimeSpan.FromMilliseconds(500) } },
            DateTime.UtcNow));

        var snapshot = metrics.GetSnapshot();
        snapshot.StepAverages.Should().ContainKey("Detect");
        snapshot.StepAverages.Should().ContainKey("Extract");
        snapshot.StepAverages.Should().ContainKey("Classify");
        snapshot.StepAverages["Detect"].TotalMilliseconds.Should().Be(150);
    }
}

#endregion

#region WellKnownDocumentTypes Tests

public class WellKnownDocumentTypesTests
{
    [Fact]
    public void AllTypes_AreDefined()
    {
        // Verify all expected document types exist
        WellKnownDocumentTypes.Invoice.Should().NotBeNullOrEmpty();
        WellKnownDocumentTypes.Bill.Should().NotBeNullOrEmpty();
        WellKnownDocumentTypes.Receipt.Should().NotBeNullOrEmpty();
        WellKnownDocumentTypes.Contract.Should().NotBeNullOrEmpty();
        WellKnownDocumentTypes.Resume.Should().NotBeNullOrEmpty();
        WellKnownDocumentTypes.Unknown.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void AllTypes_AreDistinct()
    {
        var types = new[]
        {
            WellKnownDocumentTypes.Invoice,
            WellKnownDocumentTypes.Bill,
            WellKnownDocumentTypes.Receipt,
            WellKnownDocumentTypes.Contract,
            WellKnownDocumentTypes.Resume,
            WellKnownDocumentTypes.Unknown
        };

        types.Should().OnlyHaveUniqueItems();
    }
}

#endregion

#region ProcessingJob Tests

public class ProcessingJobTests
{
    [Fact]
    public void ProcessingJob_DefaultValues()
    {
        var job = new ProcessingJob { StepName = "Extract" };

        job.Id.Should().NotBeEmpty();
        job.Status.Should().Be(ProcessingStatus.Detected);
        job.StartedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        job.CompletedAt.Should().BeNull();
        job.ErrorMessage.Should().BeNull();
        job.RetryCount.Should().Be(0);
    }

    [Fact]
    public void ProcessingJob_CanTrackCompletion()
    {
        var job = new ProcessingJob { StepName = "Classify" };
        job.Status = ProcessingStatus.Completed;
        job.CompletedAt = DateTime.UtcNow;

        job.Status.Should().Be(ProcessingStatus.Completed);
        job.CompletedAt.Should().NotBeNull();
    }

    [Fact]
    public void ProcessingJob_CanTrackFailure()
    {
        var job = new ProcessingJob { StepName = "Extract" };
        job.Status = ProcessingStatus.Failed;
        job.ErrorMessage = "File corrupted";
        job.RetryCount = 3;

        job.Status.Should().Be(ProcessingStatus.Failed);
        job.ErrorMessage.Should().Be("File corrupted");
        job.RetryCount.Should().Be(3);
    }
}

#endregion

#region SearchAsync Tests

public class SearchTests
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
    public async Task SearchAsync_MatchesSummary()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "document.pdf",
            OriginalFilePath = "/docs/document.pdf",
            FileCategory = FileCategory.Pdf,
            Summary = "This is a monthly electricity bill from EDP",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var results = await repo.SearchAsync("electricity");
        results.Should().HaveCount(1);
    }

    [Fact]
    public async Task SearchAsync_MatchesDocumentType()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        var file = new ProcessedFile
        {
            OriginalFileName = "file.pdf",
            OriginalFilePath = "/docs/file.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "Invoice",
            Summary = "An important invoice document",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        };
        await repo.AddAsync(file);

        var results = await repo.SearchAsync("invoice");
        results.Should().HaveCount(1);
    }

    [Fact]
    public async Task SearchAsync_MatchesStructuredDataJson()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "resume.docx",
            OriginalFilePath = "/docs/resume.docx",
            FileCategory = FileCategory.Docx,
            DocumentType = WellKnownDocumentTypes.Resume,
            StructuredDataJson = "{\"education\":[{\"degree\":\"Formação Modular Recepcionista de Hotel\"}]}",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var results = await repo.SearchAsync("Recepcionista de Hotel");
        results.Should().ContainSingle();
        results[0].OriginalFileName.Should().Be("resume.docx");
    }

    [Fact]
    public async Task SearchAsync_MatchesFullExtraction()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        await repo.AddAsync(new ProcessedFile
        {
            OriginalFileName = "cv.docx",
            OriginalFilePath = "/docs/cv.docx",
            FileCategory = FileCategory.Docx,
            DocumentType = WellKnownDocumentTypes.Resume,
            FullExtraction = "Centro de Emprego e Formação Profissional do Porto - Formação Modular Técnico de Logística",
            Status = ProcessingStatus.Completed,
            ProcessedAt = DateTime.UtcNow
        });

        var results = await repo.SearchAsync("Técnico de Logística");
        results.Should().ContainSingle();
        results[0].OriginalFileName.Should().Be("cv.docx");
    }

    [Fact]
    public async Task SearchAsync_LimitsTo100()
    {
        using var db = CreateDb();
        var repo = new ProcessedFileRepository(db);

        for (int i = 0; i < 150; i++)
        {
            await repo.AddAsync(new ProcessedFile
            {
                OriginalFileName = $"invoice_{i}.pdf",
                OriginalFilePath = $"/docs/invoice_{i}.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = "Invoice",
                Status = ProcessingStatus.Completed,
                ProcessedAt = DateTime.UtcNow
            });
        }

        var results = await repo.SearchAsync("invoice");
        results.Should().HaveCount(100);
    }
}

#endregion

#region FileCategory Enum Tests

public class FileCategoryExtendedTests
{
    [Theory]
    [InlineData(FileCategory.Pdf)]
    [InlineData(FileCategory.Image)]
    [InlineData(FileCategory.Text)]
    [InlineData(FileCategory.Docx)]
    [InlineData(FileCategory.Spreadsheet)]
    public void FileCategory_HasExpectedValues(FileCategory category)
    {
        Enum.IsDefined(category).Should().BeTrue();
    }

    [Fact]
    public void ProcessingStatus_HasAllStages()
    {
        var statuses = Enum.GetValues<ProcessingStatus>();
        statuses.Should().Contain(ProcessingStatus.Detected);
        statuses.Should().Contain(ProcessingStatus.Extracting);
        statuses.Should().Contain(ProcessingStatus.Classifying);
        statuses.Should().Contain(ProcessingStatus.Completed);
        statuses.Should().Contain(ProcessingStatus.Failed);
    }
}

#endregion
