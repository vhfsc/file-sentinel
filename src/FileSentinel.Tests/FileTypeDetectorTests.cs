using FluentAssertions;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;

namespace FileSentinel.Tests;

public class FileTypeDetectorTests
{
    private readonly FileTypeDetector _detector = new();

    [Theory]
    [InlineData("document.pdf", FileCategory.Pdf)]
    [InlineData("photo.jpg", FileCategory.Image)]
    [InlineData("photo.jpeg", FileCategory.Image)]
    [InlineData("photo.png", FileCategory.Image)]
    [InlineData("notes.txt", FileCategory.Text)]
    [InlineData("readme.md", FileCategory.Text)]
    [InlineData("data.csv", FileCategory.Text)]
    [InlineData("data.json", FileCategory.Text)]
    [InlineData("report.docx", FileCategory.Docx)]
    [InlineData("sheet.xlsx", FileCategory.Spreadsheet)]
    [InlineData("sheet.xls", FileCategory.Spreadsheet)]
    [InlineData("code.cs", FileCategory.Text)]
    [InlineData("script.py", FileCategory.Text)]
    [InlineData("config.yml", FileCategory.Text)]
    public async Task DetectAsync_KnownExtension_ReturnsCorrectCategory(string fileName, FileCategory expected)
    {
        // Create temp file
        var tempPath = Path.Combine(Path.GetTempPath(), fileName);
        try
        {
            await File.WriteAllTextAsync(tempPath, "test content");
            var (category, _) = await _detector.DetectAsync(tempPath);
            category.Should().Be(expected);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task DetectAsync_UnknownExtension_ReturnsTextAsFallback()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), "test.xyz");
        try
        {
            await File.WriteAllTextAsync(tempPath, "some text content");
            var (category, _) = await _detector.DetectAsync(tempPath);
            // Unknown extension with text content falls back to content-based detection
            category.Should().BeOneOf(FileCategory.Unknown, FileCategory.Text);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
