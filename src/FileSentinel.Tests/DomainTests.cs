using FluentAssertions;
using FileSentinel.Domain;

namespace FileSentinel.Tests;

public class DomainTests
{
    [Fact]
    public void ProcessedFile_DefaultValues_AreCorrect()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "test.pdf",
            OriginalFilePath = "/docs/test.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.Id.Should().NotBeEmpty();
        file.Status.Should().Be(ProcessingStatus.Detected);
        file.DocumentType.Should().Be(WellKnownDocumentTypes.Unknown);
        file.Tags.Should().BeEmpty();
        file.StructuredDataJson.Should().Be("{}");
    }

    [Fact]
    public void ProcessedFile_Tags_CanBeAdded()
    {
        var file = new ProcessedFile
        {
            OriginalFileName = "invoice.pdf",
            OriginalFilePath = "/docs/invoice.pdf",
            FileCategory = FileCategory.Pdf
        };

        file.Tags.Add(new FileTag { Name = "finance", Source = TagSource.Ai });
        file.Tags.Add(new FileTag { Name = "invoice", Source = TagSource.User });

        file.Tags.Should().HaveCount(2);
        file.Tags.Should().Contain(t => t.Name == "finance" && t.Source == TagSource.Ai);
    }

    [Fact]
    public void FileCategory_ContainsExpectedValues()
    {
        Enum.GetValues<FileCategory>().Should().Contain(FileCategory.Pdf);
        Enum.GetValues<FileCategory>().Should().Contain(FileCategory.Image);
        Enum.GetValues<FileCategory>().Should().Contain(FileCategory.Text);
        Enum.GetValues<FileCategory>().Should().Contain(FileCategory.Docx);
        Enum.GetValues<FileCategory>().Should().Contain(FileCategory.Unknown);
    }

    [Fact]
    public void ProcessingStatus_HasAllPipelineStages()
    {
        var statuses = Enum.GetValues<ProcessingStatus>();
        statuses.Should().Contain(ProcessingStatus.Detected);
        statuses.Should().Contain(ProcessingStatus.Extracting);
        statuses.Should().Contain(ProcessingStatus.Classifying);
        statuses.Should().Contain(ProcessingStatus.Completed);
        statuses.Should().Contain(ProcessingStatus.Failed);
    }
}
