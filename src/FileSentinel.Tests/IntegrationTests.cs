using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Llm;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Processing.Extractors;

namespace FileSentinel.Tests;

/// <summary>
/// Integration tests that require a running Ollama instance.
/// </summary>
[Trait("Category", "Integration")]
public class OllamaIntegrationTests
{
    private const string OllamaUrl = "http://192.168.1.134:11434";
    private const string TextModel = "qwen3:4b-instruct";
    private const string EmbeddingModel = "nomic-embed-text";

    private static async Task<bool> IsOllamaAvailable()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var response = await http.GetAsync($"{OllamaUrl}/api/tags");
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private static LlmProviderFactory CreateFactory()
    {
        var options = Options.Create(new LlmOptions
        {
            Provider = LlmProviderType.Ollama,
            OllamaUrl = OllamaUrl,
            TextModel = TextModel,
            EmbeddingModel = EmbeddingModel,
            VisionModel = "qwen3-vl:2b-instruct"
        });
        return new LlmProviderFactory(options, NullLoggerFactory.Instance);
    }

    [Fact]
    public async Task Ollama_CanConnect()
    {
        if (!await IsOllamaAvailable()) return;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var response = await http.GetAsync($"{OllamaUrl}/api/tags");
        response.IsSuccessStatusCode.Should().BeTrue();
    }

    [Fact]
    public async Task Ollama_GenerateText_ReturnsResponse()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var llm = factory.CreateLlmService();
        var result = await llm.GenerateAsync(
            "You are a helpful assistant.",
            "Say 'hello' and nothing else.",
            0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Ollama_GenerateJson_ReturnsValidClassification()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var llm = factory.CreateLlmService();
        var result = await llm.GenerateJsonAsync<ClassificationResult>(
            "Classify this document. Respond with JSON: {\"type\": \"Invoice\", \"confidence\": 0.9, \"reasoning\": \"test\"}",
            "This is a test invoice for $100 from Acme Corp, invoice number INV-2024-001.",
            0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeNull();
        result.Value.Confidence.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Ollama_GenerateEmbedding_ReturnsVector()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var embedding = factory.CreateEmbeddingService();
        var result = await embedding.GenerateEmbeddingAsync("This is a test document about invoices.");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeEmpty();
        result.Value.Length.Should().BeGreaterThan(100);
    }

    [Fact]
    public async Task Classification_CorrectlyIdentifiesInvoice()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var llm = factory.CreateLlmService();

        var invoiceText = """
            INVOICE
            Invoice Number: INV-2024-001
            Date: 2024-01-15
            
            Bill To:
            John Smith, 123 Main Street
            
            Item                    Qty    Price    Total
            Web Development          1    $5000    $5000
            Server Hosting           1     $500     $500
            Subtotal: $5500
            Tax (10%): $550
            TOTAL DUE: $6050
            Payment Terms: Net 30
            """;

        var result = await llm.GenerateJsonAsync<ClassificationResult>(
            "Classify this document. Types: Invoice, Receipt, Resume, Bill, Report, Unknown. " +
            "Respond ONLY with JSON: {\"type\": \"...\", \"confidence\": 0.95, \"reasoning\": \"...\"}",
            invoiceText, 0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(WellKnownDocumentTypes.Invoice);
        result.Value.Confidence.Should().BeGreaterThanOrEqualTo(0.7);
    }

    [Fact]
    public async Task Classification_CorrectlyIdentifiesResume()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var llm = factory.CreateLlmService();

        var resumeText = """
            JOHN DOE
            Software Engineer
            john.doe@email.com | +1-555-0100
            
            EXPERIENCE
            Senior Developer - Tech Corp (2020-Present)
            - Led team of 5 developers
            - Implemented CI/CD pipeline
            
            Developer - StartupCo (2017-2020)
            - Built REST APIs
            
            EDUCATION
            B.S. Computer Science - State University (2017)
            
            SKILLS
            C#, .NET, TypeScript, React, Docker
            """;

        var result = await llm.GenerateJsonAsync<ClassificationResult>(
            "Classify this document. Types: Invoice, Receipt, Resume, Bill, Report, Unknown. " +
            "Respond ONLY with JSON: {\"type\": \"...\", \"confidence\": 0.95, \"reasoning\": \"...\"}",
            resumeText, 0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(WellKnownDocumentTypes.Resume);
        result.Value.Confidence.Should().BeGreaterThanOrEqualTo(0.7);
    }

    [Fact]
    public async Task Classification_CorrectlyIdentifiesBill()
    {
        if (!await IsOllamaAvailable()) return;

        var factory = CreateFactory();
        var llm = factory.CreateLlmService();

        var billText = """
            WATER UTILITY COMPANY
            Monthly Service Statement
            
            Account: 98765-4321
            Service Address: 456 Oak Drive
            Billing Period: March 1 - March 31, 2024
            
            Water Usage: 12,500 gallons
            Rate: $0.008/gallon
            Water Charges: $100.00
            Sewer Service: $45.00
            Total Current Charges: $150.00
            AMOUNT DUE: $150.00
            Due Date: April 15, 2024
            """;

        var result = await llm.GenerateJsonAsync<ClassificationResult>(
            "Classify this document. Types: Invoice, Receipt, Resume, Bill, Report, Unknown. " +
            "Respond ONLY with JSON: {\"type\": \"...\", \"confidence\": 0.95, \"reasoning\": \"...\"}",
            billText, 0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be(WellKnownDocumentTypes.Bill);
        result.Value.Confidence.Should().BeGreaterThanOrEqualTo(0.7);
    }
}

public class ExtractorTests
{
    [Fact]
    public async Task TextExtractor_ExtractsContent()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "This is a test text file.\nLine 2.\nLine 3.");

        try
        {
            var extractor = new TextContentExtractor();
            var result = await extractor.ExtractAsync(tempFile);

            result.IsSuccess.Should().BeTrue();
            result.Value.Should().Contain("test text file");
            result.Value.Should().Contain("Line 2");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileTypeDetector_DetectsTextFiles()
    {
        var detector = new FileTypeDetector();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.txt");
        File.WriteAllText(tempFile, "Hello world");

        try
        {
            var (category, mimeType) = await detector.DetectAsync(tempFile);
            category.Should().Be(FileCategory.Text);
            mimeType.Should().Contain("text");
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileTypeDetector_DetectsPdfByExtension()
    {
        var detector = new FileTypeDetector();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.pdf");
        File.WriteAllText(tempFile, "%PDF-1.4 minimal file");

        try
        {
            var (category, _) = await detector.DetectAsync(tempFile);
            category.Should().Be(FileCategory.Pdf);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileTypeDetector_DetectsDocxByExtension()
    {
        var detector = new FileTypeDetector();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.docx");
        File.WriteAllText(tempFile, "not really a docx");

        try
        {
            var (category, _) = await detector.DetectAsync(tempFile);
            category.Should().Be(FileCategory.Docx);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task FileTypeDetector_DetectsImageByExtension()
    {
        var detector = new FileTypeDetector();
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid()}.jpg");
        File.WriteAllText(tempFile, "not really a jpeg");

        try
        {
            var (category, _) = await detector.DetectAsync(tempFile);
            category.Should().Be(FileCategory.Image);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
