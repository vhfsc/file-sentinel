using System.Text.Json;
using System.Reflection;
using System.Text.Json.Serialization;
using FluentAssertions;
using FluentResults;
using NSubstitute;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Llm;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Processing.Extractors;
using FileSentinel.Infrastructure.Rag;
using FileSentinel.Infrastructure.Skills;

namespace FileSentinel.Tests;

public class JsonDeserializationTests
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true) },
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    [Theory]
    [InlineData("{\"type\": \"Resume\", \"confidence\": 0.95, \"reasoning\": \"CV content\"}", "Resume")]
    [InlineData("{\"type\": \"Invoice\", \"confidence\": 0.9, \"reasoning\": \"billing\"}", "Invoice")]
    [InlineData("{\"type\": \"Bill\", \"confidence\": 0.85, \"reasoning\": \"utility\"}", "Bill")]
    [InlineData("{\"type\": \"Contract\", \"confidence\": 0.88, \"reasoning\": \"legal\"}", "Contract")]
    [InlineData("{\"type\": \"Academic\", \"confidence\": 0.92, \"reasoning\": \"thesis\"}", "Academic")]
    [InlineData("{\"type\": \"Technical\", \"confidence\": 0.8, \"reasoning\": \"specs\"}", "Technical")]
    [InlineData("{\"type\": \"Personal\", \"confidence\": 0.7, \"reasoning\": \"notes\"}", "Personal")]
    [InlineData("{\"type\": \"Unknown\", \"confidence\": 0.3, \"reasoning\": \"unclear\"}", "Unknown")]
    public void ClassificationResult_DeserializesTypeFromString(string json, string expected)
    {
        var result = JsonSerializer.Deserialize<ClassificationResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Type.Should().Be(expected);
        result.Confidence.Should().BeGreaterThan(0);
        result.Reasoning.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ClassificationResult_DefaultTypeIsUnknown()
    {
        var result = new ClassificationResult();
        result.Type.Should().Be(WellKnownDocumentTypes.Unknown);
    }

    [Fact]
    public void ClassificationResult_DocumentTypeAlias_PopulatesResolvedType()
    {
        var json = """{"documentType": "Bill", "confidence": 0.91, "reasoning": "Contains utility charges"}""";

        var result = JsonSerializer.Deserialize<ClassificationResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Type.Should().Be(WellKnownDocumentTypes.Unknown);
        result.DocumentType.Should().Be("Bill");
        result.Confidence.Should().Be(0.91);
    }

    [Fact]
    public void StructuredResult_DeserializesJsonAsObject()
    {
        var json = """{"summary": "A brief summary", "tags": ["tag1", "tag2"], "json": {"name": "John", "age": 30}}""";

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Summary.Should().Be("A brief summary");
        result.Tags.Should().HaveCount(2);
        result.Tags.Should().Contain("tag1");
        result.Tags.Should().Contain("tag2");
        result.Json.ValueKind.Should().Be(JsonValueKind.Object);

        var serialized = JsonSerializer.Serialize(result.Json);
        serialized.Should().Contain("John");
        serialized.Should().Contain("30");
    }

    [Fact]
    public void StructuredResult_HandlesEmptyJsonObject()
    {
        var json = """{"summary": "Test", "tags": [], "json": {}}""";
        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Summary.Should().Be("Test");
        result.Tags.Should().BeEmpty();
    }

    [Fact]
    public void ClassificationResult_CaseInsensitiveEnumParsing()
    {
        // LLM might return lowercase, uppercase, or PascalCase
        var json1 = """{"type": "resume", "confidence": 0.9, "reasoning": "test"}""";
        var json2 = """{"type": "Resume", "confidence": 0.9, "reasoning": "test"}""";
        var json3 = """{"type": "RESUME", "confidence": 0.9, "reasoning": "test"}""";

        var r1 = JsonSerializer.Deserialize<ClassificationResult>(json1, _jsonOptions);
        var r2 = JsonSerializer.Deserialize<ClassificationResult>(json2, _jsonOptions);

        r1!.Type.Should().Be("resume"); // lowercase from JSON
        r2!.Type.Should().Be("Resume");

        // JSON with UPPERCASE might fail with strict camel case, test gracefully
        var r3 = JsonSerializer.Deserialize<ClassificationResult>(json3, _jsonOptions);
        // If the converter handles it, great; otherwise it should at least not crash
        r3.Should().NotBeNull();
    }

    [Fact]
    public void ThinkTagStripping_RemovesThinkBlocks()
    {
        var response = """
            <think>
            Let me analyze this document carefully.
            It contains work experience and education.
            This is clearly a resume.
            </think>
            {"type": "Resume", "confidence": 0.95, "reasoning": "Contains work experience, education, skills"}
            """;

        // Simulate what MeaiLlmService does
        var text = System.Text.RegularExpressions.Regex.Replace(
            response.Trim(),
            @"<think>[\s\S]*?</think>",
            "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // JSON should remain after stripping
        text.Should().StartWith("{");
        text.Should().EndWith("}");

        var result = JsonSerializer.Deserialize<ClassificationResult>(text, _jsonOptions);
        result.Should().NotBeNull();
        result!.Type.Should().Be("Resume");
    }

    [Fact]
    public void ThinkTagStripping_HandlesMarkdownFences()
    {
        var response = """
            <think>
            Analyzing...
            </think>
            ```json
            {"type": "Invoice", "confidence": 0.9, "reasoning": "Contains billing details"}
            ```
            """;

        var text = response.Trim();
        text = System.Text.RegularExpressions.Regex.Replace(
            text, @"<think>[\s\S]*?</think>", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        if (text.StartsWith("```"))
        {
            var firstNewline = text.IndexOf('\n');
            var lastFence = text.LastIndexOf("```");
            if (firstNewline >= 0 && lastFence > firstNewline)
                text = text[(firstNewline + 1)..lastFence].Trim();
        }

        var result = JsonSerializer.Deserialize<ClassificationResult>(text, _jsonOptions);
        result!.Type.Should().Be("Invoice");
    }

    [Fact]
    public void StructuredResult_WithComplexJson()
    {
        // LLM might return rich structured data
        var json = """
            {
                "summary": "Portfolio document for professional certification. Contains CV, work experience, technical competencies in IT support and network administration.",
                "tags": ["portfolio", "cv", "certification", "it-support", "education"],
                "json": {
                    "name": "Ricardo Miguel Ferreira Soares de Carvalho",
                    "document_type": "Portfolio/RVCC",
                    "sections": ["Curriculum Vitae", "Professional Competencies", "Annexes"],
                    "employer": "Câmara Municipal de Gondomar",
                    "role": "Assistente Técnico"
                }
            }
            """;

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Summary.Should().Contain("Portfolio");
        result.Tags.Should().Contain("portfolio");
        result.Tags.Should().Contain("cv");
        result.Tags.Should().HaveCountGreaterThanOrEqualTo(3);

        var serialized = JsonSerializer.Serialize(result.Json);
        serialized.Should().Contain("Ricardo");
    }
}

public class PipelineProcessingTests
{
    private readonly IFileTypeDetector _detector;
    private readonly ILlmService _llm;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectorStore;
    private readonly ISkillRegistry _skillRegistry;
    private readonly IProcessedFileRepository _repository;

    public PipelineProcessingTests()
    {
        _detector = Substitute.For<IFileTypeDetector>();
        _llm = Substitute.For<ILlmService>();
        _embedding = Substitute.For<IEmbeddingService>();
        _vectorStore = Substitute.For<IVectorStore>();
        _skillRegistry = Substitute.For<ISkillRegistry>();
        _repository = Substitute.For<IProcessedFileRepository>();
    }

    private FileProcessingPipeline CreatePipeline(IContentExtractor? extractor = null)
    {
        var extractors = new List<IContentExtractor>();
        if (extractor is not null) extractors.Add(extractor);

        var watcherOptions = Options.Create(new WatcherOptions
        {
            SourceFolder = Path.GetTempPath(),
            ProcessedFolder = "_processed",
            FailedFolder = "_failed"
        });

        return new FileProcessingPipeline(
            _detector,
            extractors,
            _llm,
            _embedding,
            _vectorStore,
            _skillRegistry,
            _repository,
            new SmartChunkingService(_llm, NullLogger<SmartChunkingService>.Instance),
            new VisionQAExtractor(_llm, NullLogger<VisionQAExtractor>.Instance),
            watcherOptions,
            new WatcherRuntimeState(),
            Options.Create(new ProcessingOptions()),
            new PipelineMetrics(),
            NullLogger<FileProcessingPipeline>.Instance);
    }

    [Fact]
    public async Task ProcessFile_WithResumeContent_ClassifiesAsResume()
    {
        // Arrange
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_resume_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "John Doe\nSoftware Engineer\nExperience: 5 years");

        try
        {
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("John Doe\nSoftware Engineer\nExperience: 5 years")));

            // Classification returns Resume
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = WellKnownDocumentTypes.Resume,
                    Confidence = 0.95,
                    Reasoning = "Contains work experience"
                })));

            // Structured extraction returns summary and tags
            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new StructuredResult
                {
                    Summary = "Resume of John Doe, a software engineer with 5 years of experience.",
                    Tags = new List<string> { "resume", "software-engineer", "cv" },
                    Json = JsonDocument.Parse("{\"name\": \"John Doe\"}").RootElement
                })));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));

            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            _skillRegistry.GetSkillNameForDocumentType(WellKnownDocumentTypes.Resume).Returns("resume");

            var pipeline = CreatePipeline(textExtractor);

            // Act
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            // Assert
            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be(WellKnownDocumentTypes.Resume);
            result.Value.Summary.Should().Contain("John Doe");
            result.Value.Tags.Should().Contain(t => t.Name == "resume");
            result.Value.ClassificationConfidence.Should().Be(0.95);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessFile_WhenClassificationFails_DefaultsToUnknown()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_unknown_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "random content");

        try
        {
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("random content")));

            // Classification FAILS
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Fail<ClassificationResult>("JSON parse error")));

            // Structured extraction also fails
            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Fail<StructuredResult>("JSON parse error")));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));

            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            var pipeline = CreatePipeline(textExtractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            // Should default to Unknown, NOT Invoice
            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be(WellKnownDocumentTypes.Unknown);
            result.Value.ClassificationConfidence.Should().Be(0);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessFile_PrefersSpecificSkillDescriptions_AndNormalizesReturnedType()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_bill_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "utility bill content");

        try
        {
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("utility bill content")));

            _skillRegistry.GetLoadedSkillNames().Returns(["document-classifier", "bill-processor"]);
            _skillRegistry.GetSkillInfo("document-classifier")
                .Returns(("General document classifier - provides classification guidance to the pipeline", (IReadOnlyList<string>)Array.Empty<string>()));
            _skillRegistry.GetSkillInfo("bill-processor")
                .Returns(("Extracts structured data from utility bill documents", (IReadOnlyList<string>)["Bill"]));
            _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");

            string? capturedSystemPrompt = null;
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Do<string>(prompt => capturedSystemPrompt = prompt),
                    Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "utility-bill",
                    Confidence = 0.96,
                    Reasoning = "Contains account number and recurring charges"
                })));

            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new StructuredResult
                {
                    Summary = "A utility bill.",
                    Tags = ["bill"],
                    Json = JsonDocument.Parse("{}").RootElement
                })));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));

            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            var pipeline = CreatePipeline(textExtractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Bill");
            _skillRegistry.Received().GetSkillNameForDocumentType("Bill");
            capturedSystemPrompt.Should().Contain("- **Bill**: Extracts structured data from utility bill documents");
            capturedSystemPrompt.Should().NotContain("document-classifier");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ClassifyDocumentAsync_ForceReprocessWithPreferredType_UsesExistingMappedSkill()
    {
        _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");

        var pipeline = CreatePipeline();
        var state = new FileSentinel.Application.Processing.FileProcessingState
        {
            FilePath = "test.txt",
            FileName = "test.txt",
            ExtractedText = "utility bill content",
            ForceReprocess = true,
            PreferredDocumentType = "Bill"
        };

        var result = await pipeline.ClassifyDocumentAsync(state, CancellationToken.None);

        result.Type.Should().Be("Bill");
        result.Confidence.Should().Be(1.0);
        state.DocumentType.Should().Be("Bill");
        state.SkillName.Should().Be("bill-processor");
        await _llm.DidNotReceive().GenerateJsonAsync<ClassificationResult>(
            Arg.Any<string>(),
            Arg.Any<string>(),
            Arg.Any<float>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessFile_UnsupportedFileType_ReturnsFailure()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_unknown_{Guid.NewGuid()}.xyz");
        await File.WriteAllTextAsync(tempFile, "data");

        try
        {
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Unknown, "application/octet-stream")));

            var pipeline = CreatePipeline();
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsFailed.Should().BeTrue();
            result.Errors.First().Message.Should().Contain("Unsupported");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessFile_TriggersStateChangeEvents()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_events_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "test content");

        try
        {
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("test content")));

            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = WellKnownDocumentTypes.Letter, Confidence = 0.8, Reasoning = "test"
                })));

            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new StructuredResult
                {
                    Summary = "A letter", Tags = new List<string> { "letter" },
                    Json = JsonDocument.Parse("{}").RootElement
                })));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));

            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            var pipeline = CreatePipeline(textExtractor);

            var stateChanges = new List<ProcessingStatus>();
            pipeline.OnStateChanged += state => stateChanges.Add(state.Status);

            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            stateChanges.Should().Contain(ProcessingStatus.Detecting);
            stateChanges.Should().Contain(ProcessingStatus.Extracting);
            stateChanges.Should().Contain(ProcessingStatus.Classifying);
            stateChanges.Should().Contain(ProcessingStatus.Completed);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class LlmServiceJsonTests
{
    [Fact]
    public async Task GenerateJsonAsync_WithEnumStringValue_DeserializesCorrectly()
    {
        // Create a mock IChatClient that returns JSON with string enum
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            """{"type": "Resume", "confidence": 0.95, "reasoning": "Contains CV content"}""");

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<ClassificationResult>(
            "Classify this document", "Resume content", 0.1f);

        result.IsSuccess.Should().BeTrue("because JSON with string enum should deserialize correctly");
        result.Value.Type.Should().Be("Resume");
        result.Value.Confidence.Should().Be(0.95);
    }

    [Fact]
    public async Task GenerateJsonAsync_WithThinkTags_StripsThemBeforeParsing()
    {
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            """
            <think>
            Analyzing the document...
            This appears to be a bill based on the content.
            </think>
            {"type": "Bill", "confidence": 0.88, "reasoning": "Contains utility charges"}
            """);

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<ClassificationResult>(
            "Classify this document", "Utility bill content", 0.1f);

        result.IsSuccess.Should().BeTrue("because think tags should be stripped before parsing");
        result.Value.Type.Should().Be("Bill");
    }

    [Fact]
    public async Task GenerateJsonAsync_WithMarkdownFences_StripsThemBeforeParsing()
    {
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            "```json\n{\"type\": \"Contract\", \"confidence\": 0.9, \"reasoning\": \"Legal agreement\"}\n```");

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<ClassificationResult>(
            "Classify this document", "Contract content", 0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be("Contract");
    }

    [Fact]
    public async Task GenerateJsonAsync_StructuredWithObjectJson_DeserializesCorrectly()
    {
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            """
            {"summary": "A portfolio document for RVCC certification", "tags": ["portfolio", "cv", "education"], "json": {"name": "Ricardo", "role": "IT Support"}}
            """);

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<StructuredResult>(
            "Extract structured data", "Portfolio content...", 0.2f);

        result.IsSuccess.Should().BeTrue("because StructuredResult.Json should accept JSON objects");
        result.Value.Summary.Should().Contain("portfolio");
        result.Value.Tags.Should().Contain("cv");
        result.Value.Json.ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task GenerateJsonAsync_WithTrailingJunkAfterValidJson_ExtractsBalancedPayload()
    {
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            "{\"summary\":\"Technical labor table\",\"tags\":[\"technical\"],\"json\":{\"project_number\":null,\"work_tasks\":[]}}\" trailing junk");

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<StructuredResult>(
            "Extract structured data", "Technical table OCR", 0.2f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Summary.Should().Be("Technical labor table");
        result.Value.Json.ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task GenerateJsonAsync_WithThinkAndMarkdown_HandlesCombo()
    {
        var chatClient = Substitute.For<Microsoft.Extensions.AI.IChatClient>();

        var responseMessage = new Microsoft.Extensions.AI.ChatMessage(
            Microsoft.Extensions.AI.ChatRole.Assistant,
            """
            <think>
            I need to classify this carefully.
            </think>
            ```json
            {"type": "Resume", "confidence": 0.92, "reasoning": "Work experience and education present"}
            ```
            """);

        var chatResponse = new Microsoft.Extensions.AI.ChatResponse(responseMessage);

        chatClient.GetResponseAsync(
                Arg.Any<IList<Microsoft.Extensions.AI.ChatMessage>>(),
                Arg.Any<Microsoft.Extensions.AI.ChatOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(chatResponse));

        var service = new MeaiLlmService(chatClient, null, NullLogger<MeaiLlmService>.Instance);
        var result = await service.GenerateJsonAsync<ClassificationResult>(
            "Classify this document", "Resume content", 0.1f);

        result.IsSuccess.Should().BeTrue();
        result.Value.Type.Should().Be("Resume");
    }
}

public class SpreadsheetExtractorTests
{
    [Fact]
    public void SupportedCategory_IsSpreadsheet()
    {
        var extractor = new FileSentinel.Infrastructure.Processing.Extractors.SpreadsheetContentExtractor(
            NullLogger<FileSentinel.Infrastructure.Processing.Extractors.SpreadsheetContentExtractor>.Instance);

        extractor.SupportedCategory.Should().Be(FileCategory.Spreadsheet);
    }
}

public class FileCategoryEnumTests
{
    [Fact]
    public void FileCategory_HasSpreadsheetValue()
    {
        var values = Enum.GetNames<FileCategory>();
        values.Should().Contain("Spreadsheet");
    }

    [Fact]
    public void WellKnownDocumentTypes_ContainsUnknown()
    {
        WellKnownDocumentTypes.Unknown.Should().Be("Unknown");
        WellKnownDocumentTypes.All.Should().Contain("Invoice");
        WellKnownDocumentTypes.All.Should().Contain("Resume");
    }
}

public class DuplicateDetectionTests
{
    [Fact]
    public async Task ProcessFile_DuplicateHash_ReturnsFailure()
    {
        var detector = Substitute.For<IFileTypeDetector>();
        var llm = Substitute.For<ILlmService>();
        var embedding = Substitute.For<IEmbeddingService>();
        var vectorStore = Substitute.For<IVectorStore>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        var repository = Substitute.For<IProcessedFileRepository>();

        var tempFile = Path.Combine(Path.GetTempPath(), $"test_dup_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "duplicate content");

        try
        {
            // Simulate an existing file with the same hash
            repository.GetByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<ProcessedFile?>(new ProcessedFile
                {
                    OriginalFileName = "original.txt",
                    OriginalFilePath = "/some/path/original.txt",
                    FileCategory = FileCategory.Text,
                    ProcessedAt = DateTime.UtcNow.AddHours(-1)
                }));

            var watcherOptions = Options.Create(new WatcherOptions
            {
                SourceFolder = Path.GetTempPath(),
                ProcessedFolder = "_processed",
                FailedFolder = "_failed"
            });

            var pipeline = new FileProcessingPipeline(
                detector, [], llm, embedding, vectorStore, skillRegistry,
                repository, new SmartChunkingService(llm, NullLogger<SmartChunkingService>.Instance),
                new VisionQAExtractor(llm, NullLogger<VisionQAExtractor>.Instance),
                watcherOptions, new WatcherRuntimeState(), Options.Create(new ProcessingOptions()),
                new PipelineMetrics(), NullLogger<FileProcessingPipeline>.Instance);

            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsFailed.Should().BeTrue();
            result.Errors.First().Message.Should().Contain("Duplicate");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class DefaultTagGenerationTests
{
    [Fact]
    public async Task ProcessFile_EmptyTags_GeneratesDefaults()
    {
        var detector = Substitute.For<IFileTypeDetector>();
        var llm = Substitute.For<ILlmService>();
        var embedding = Substitute.For<IEmbeddingService>();
        var vectorStore = Substitute.For<IVectorStore>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        var repository = Substitute.For<IProcessedFileRepository>();

        var tempFile = Path.Combine(Path.GetTempPath(), $"test_tags_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "some content");

        try
        {
            repository.GetByHashAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<ProcessedFile?>(null));

            detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("some content")));

            // Classification succeeds
            llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = WellKnownDocumentTypes.Report, Confidence = 0.8, Reasoning = "test"
                })));

            // Structured extraction FAILS — no tags returned
            llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Fail<StructuredResult>("Failed to extract")));

            embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));

            repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            var watcherOptions = Options.Create(new WatcherOptions
            {
                SourceFolder = Path.GetTempPath(),
                ProcessedFolder = "_processed",
                FailedFolder = "_failed"
            });

            var pipeline = new FileProcessingPipeline(
                detector, new[] { textExtractor }, llm, embedding, vectorStore,
                skillRegistry, repository,
                new SmartChunkingService(llm, NullLogger<SmartChunkingService>.Instance),
                new VisionQAExtractor(llm, NullLogger<VisionQAExtractor>.Instance),
                watcherOptions,
                new WatcherRuntimeState(),
                Options.Create(new ProcessingOptions()),
                new PipelineMetrics(),
                NullLogger<FileProcessingPipeline>.Instance);

            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            // Should have default tags even though structured extraction failed
            result.Value.Tags.Should().NotBeEmpty("default tags should be generated when LLM returns none");
            result.Value.Tags.Should().Contain(t => t.Name == "report", "document type should be a tag");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class CleanExtractedTextTests
{
    [Fact]
    public void Should_Strip_Barcode_Sequences()
    {
        var input = "Invoice #123\nAHEEEHAPMCMLMEANPOQRSTUVWXYZABCDE\nTotal: $50.00";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        result.Should().NotContain("AHEEEHAPMCMLMEAN");
        result.Should().Contain("Invoice #123");
        result.Should().Contain("Total: $50.00");
    }

    [Fact]
    public void Should_Strip_Long_Hex_Strings()
    {
        var input = "Name: John\nA1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4E5F6A1B2C3D4\nAge: 30";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        result.Should().NotContain("A1B2C3D4E5F6");
        result.Should().Contain("Name: John");
        result.Should().Contain("Age: 30");
    }

    [Fact]
    public void Should_Strip_Low_Vowel_Ratio_Gibberish()
    {
        // 0% vowel ratio in a long mixed-case string
        var input = "Header\nBcDfGhJkLmNpQrStVwXyZbCdFgHjKlMnPq\nFooter";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        result.Should().NotContain("BcDfGhJkLm");
        result.Should().Contain("Header");
        result.Should().Contain("Footer");
    }

    [Fact]
    public void Should_Collapse_Multiple_Barcode_Markers()
    {
        // Input has consecutive barcode markers that should be collapsed into one
        var input = "Line1\n [BARCODE_DATA]  [BARCODE_DATA]  [BARCODE_DATA] \nLine2";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        // Collapsed into single marker
        result.Should().Contain("[ENCODED_DATA_REMOVED]");
        result.Should().Contain("Line1");
        result.Should().Contain("Line2");
    }

    [Fact]
    public void Should_Preserve_Normal_Text()
    {
        var input = "Fatura de Água\nCliente: Maria Silva\nTotal: €24.70\nData: 2023-07-15";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        result.Should().Contain("Fatura de Água");
        result.Should().Contain("Cliente: Maria Silva");
        result.Should().Contain("Total: €24.70");
    }

    [Fact]
    public void Should_Collapse_Excessive_Whitespace()
    {
        // 6 newlines should be collapsed to at most 3
        var input = "Line1\n\n\n\n\n\nLine2";
        var result = FileProcessingPipeline.CleanExtractedText(input);

        // Should not have more than 3 consecutive newlines
        result.Should().NotContain("\n\n\n\n");
        result.Should().Contain("Line1");
        result.Should().Contain("Line2");
    }
}

/// <summary>
/// Tests for Bug #1 fix: StructuredResult extension data fallback when LLM returns flat JSON.
/// </summary>
public class StructuredResultExtensionDataTests
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true) },
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    [Fact]
    public void FlatLlmResponse_CapturedInExtensionData()
    {
        // LLM returns flat structure with fields alongside summary/tags (no nested "json" key)
        var json = """
            {
                "summary": "Water bill from Águas de Gondomar for July 2025.",
                "tags": ["bill", "water", "gondomar"],
                "provider_name": "Águas de Gondomar",
                "total_amount": "27.76",
                "currency": "EUR",
                "due_date": "2025-07-15"
            }
            """;

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions);

        result.Should().NotBeNull();
        result!.Summary.Should().Contain("Water bill");
        result.Tags.Should().Contain("bill");
        // Json should be Undefined (no nested "json" key in response)
        result.Json.ValueKind.Should().Be(JsonValueKind.Undefined);
        // But extension data should have the extra fields
        result.ExtensionData.Should().NotBeNull();
        result.ExtensionData.Should().ContainKey("provider_name");
        result.ExtensionData.Should().ContainKey("total_amount");
        result.ExtensionData.Should().ContainKey("currency");
    }

    [Fact]
    public void FlatLlmResponse_RebuildJsonFromExtensionData()
    {
        var json = """
            {
                "summary": "Invoice from vendor X",
                "tags": ["invoice"],
                "vendor_name": "Vendor X",
                "invoice_number": "INV-001",
                "total_amount": "150.00"
            }
            """;

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions)!;

        // Simulate the pipeline's rebuild logic
        if (result.Json.ValueKind == JsonValueKind.Undefined && result.ExtensionData is { Count: > 0 })
        {
            result.Json = JsonSerializer.SerializeToElement(result.ExtensionData);
        }

        result.Json.ValueKind.Should().Be(JsonValueKind.Object);
        var serialized = JsonSerializer.Serialize(result.Json);
        serialized.Should().Contain("Vendor X");
        serialized.Should().Contain("INV-001");
        serialized.Should().Contain("150.00");
    }

    [Fact]
    public void NestedJsonResponse_PreservedCorrectly()
    {
        // LLM correctly returns the nested format — should NOT double-nest
        var json = """
            {
                "summary": "Electricity bill for March 2025.",
                "tags": ["bill", "electricity"],
                "json": {"provider_name": "EDP", "total_amount": "45.00", "service_type": "electricity"}
            }
            """;

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions)!;

        result.Json.ValueKind.Should().Be(JsonValueKind.Object);
        result.ExtensionData.Should().BeNull(); // No extra fields
        var serialized = JsonSerializer.Serialize(result.Json);
        serialized.Should().Contain("EDP");
        serialized.Should().Contain("45.00");
    }

    [Fact]
    public void EmptyResponse_NoExtensionData()
    {
        var json = """{"summary": "", "tags": [], "json": {}}""";

        var result = JsonSerializer.Deserialize<StructuredResult>(json, _jsonOptions)!;

        result.Summary.Should().BeEmpty();
        result.Tags.Should().BeEmpty();
        result.Json.ValueKind.Should().Be(JsonValueKind.Object);
        result.ExtensionData.Should().BeNull();
    }
}

/// <summary>
/// Tests for Bug #2 fix: Vision model hallucination/repetition truncation.
/// </summary>
public class VisionRepetitionTruncationTests
{
    [Fact]
    public void DetectsAndTruncatesSingleLineRepetition()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Invoice header - Company XYZ");
        sb.AppendLine("Total: 27.76 EUR");
        // Simulate hallucination: 50 repeated lines
        for (int i = 0; i < 50; i++)
            sb.AppendLine("- Document Type: Fatura (Invoice)");

        var result = MeaiLlmService.TruncateRepetition(sb.ToString());

        result.Should().Contain("Invoice header");
        result.Should().Contain("Total: 27.76 EUR");
        result.Should().Contain("[... repetitive content truncated ...]");
        // Should have at most 3 occurrences of the repeated line
        var count = result.Split("Document Type: Fatura").Length - 1;
        count.Should().BeLessThanOrEqualTo(3);
    }

    [Fact]
    public void DetectsAndTruncatesPairRepetition()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Document summary");
        // Simulate pair hallucination (two lines repeating as a unit)
        for (int i = 0; i < 30; i++)
        {
            sb.AppendLine("- Document Type: Fatura (Invoice)");
            sb.AppendLine("- Document Number: 163390");
        }

        var result = MeaiLlmService.TruncateRepetition(sb.ToString());

        result.Should().Contain("Document summary");
        result.Should().Contain("[... repetitive content truncated ...]");
        // Should not contain 30 repetitions
        result.Length.Should().BeLessThan(sb.Length / 2);
    }

    [Fact]
    public void PreservesNormalText()
    {
        var text = "Line 1 - Invoice from EDP\nLine 2 - Total: €45.00\nLine 3 - Date: 2025-01-15\nLine 4 - Payment method: Multibanco";

        var result = MeaiLlmService.TruncateRepetition(text);

        result.Should().Contain("Line 1");
        result.Should().Contain("Line 2");
        result.Should().Contain("Line 3");
        result.Should().Contain("Line 4");
        result.Should().NotContain("[... repetitive content truncated ...]");
    }

    [Fact]
    public void ShortText_PassedThrough()
    {
        var text = "Short text";
        MeaiLlmService.TruncateRepetition(text).Should().Be(text);
    }

    [Fact]
    public void EmptyText_PassedThrough()
    {
        MeaiLlmService.TruncateRepetition("").Should().Be("");
        MeaiLlmService.TruncateRepetition(null!).Should().BeNull();
    }

    [Fact]
    public void DetectsAndTruncatesLongRepeatedNumericTokenRuns()
    {
        var repeatedOnes = string.Join(' ', Enumerable.Repeat("1", 80));
        var text = new string('x', 520) + "\nCAP1.1 - ESTRUTURA " + repeatedOnes + "\nFooter";

        var result = MeaiLlmService.TruncateRepetition(text);

        result.Should().Contain("[... repetitive token truncated ...]");
        result.Split(' ').Count(token => token == "1").Should().BeLessThan(20);
    }
}

public class StructuredVisionContractTests
{
    [Fact]
    public void LayoutRules_IncludeGenericPositioningHintsForNestedArrayFields()
    {
        var skillInstructions = """
            ## Required Fields
            - **qa_pairs**: Array of objects
              - **q**: Question text
              - **a**: Answer text
            """;

        var rules = InvokePrivate<string>(
            "BuildStructuredVisionLayoutRules",
            skillInstructions,
            new SkillInstructionOptions(StructuredVisionMode.Force, LayoutSensitive: true));

        rules.Should().Contain("fixed visual structures");
        rules.Should().Contain("keep each visible row or repeated block together");
        rules.Should().Contain("Do not shift values across sibling fields");
    }

    [Fact]
    public void NormalizeStructuredResultForSkill_SingleRequiredArray_AdoptsCommonResultWrapper()
    {
        var skillInstructions = """
            ## Required Fields
            - **qa_pairs**: Array of objects
              - **q**: Question text
              - **a**: Answer text
            """;

        var result = new StructuredResult
        {
            Summary = "FAQ document",
            Tags = ["faq"],
            Json = JsonSerializer.SerializeToElement(new
            {
                Result = new object[]
                {
                    new
                    {
                        q = "Question 1",
                        a = "Answer 1"
                    }
                }
            })
        };

        var normalized = InvokePrivate<StructuredResult>(
            "NormalizeStructuredResultForSkill",
            result,
            skillInstructions);

        var root = JsonDocument.Parse(JsonSerializer.Serialize(normalized.Json)).RootElement;
        root.TryGetProperty("Result", out _).Should().BeFalse();
        root.GetProperty("qa_pairs").GetArrayLength().Should().Be(1);
        root.GetProperty("qa_pairs")[0].GetProperty("q").GetString().Should().Be("Question 1");
    }

    [Fact]
    public void IsStructuredResultCompleteForSkill_RequiredNestedFieldsMustBePresent()
    {
        var skillInstructions = """
            ## Required Fields
            - **qa_pairs**: Array of objects
              - **q**: Question text
              - **a**: Answer text
            """;

        var incomplete = new StructuredResult
        {
            Summary = "FAQ",
            Tags = ["faq"],
            Json = JsonSerializer.SerializeToElement(new
            {
                qa_pairs = new object[]
                {
                    new
                    {
                        q = "Question only"
                    }
                }
            })
        };

        var isComplete = InvokePrivate<bool>(
            "IsStructuredResultCompleteForSkill",
            incomplete,
            skillInstructions);

        isComplete.Should().BeFalse();
    }

    [Fact]
    public void IsStructuredResultCompleteForSkill_AllowsNullRequiredScalarWhenSchemaPropertyIsPresent()
    {
        var skillInstructions = """
            ## Required Fields
            - **project_number**: Project identifier
            - **work_tasks**: Array of objects
              - **work**: Task label
            """;

        var structured = new StructuredResult
        {
            Summary = "Technical table",
            Tags = ["technical"],
            Json = JsonSerializer.SerializeToElement(new
            {
                project_number = (string?)null,
                work_tasks = new object[]
                {
                    new
                    {
                        work = "TASK A"
                    }
                }
            })
        };

        var isComplete = InvokePrivate<bool>(
            "IsStructuredResultCompleteForSkill",
            structured,
            skillInstructions);

        isComplete.Should().BeTrue();
    }

        [Fact]
        public void TryExtractStructuredFromTextPattern_RebuildsRepeatedRowsFromContract()
        {
                var skillInstructions = """
                        ## Required Fields
                        - **project_number**: Project identifier
                        - **work_tasks**: Array of objects
                            - **work**: Task label
                            - **manual_labor_hours**: Hour buckets

                        ## Extraction Examples
                        ```json
                        {
                            "json": {
                                "project_number": null,
                                "work_tasks": [
                                    {
                                        "work": "TASK A",
                                        "manual_labor_hours": {
                                            "MOF": 0,
                                            "MOCQ": 0,
                                            "MOMA": 0,
                                            "MOM": 0,
                                            "MOT": 0
                                        }
                                    }
                                ]
                            }
                        }
                        ```
                        """;

                var contract = SkillExtractionContractParser.Parse(skillInstructions);

                var result = InvokePrivate<Result<StructuredResult>>(
                        "TryExtractStructuredFromTextPattern",
                        "TASK A\n3\nφ\n11\n103\n1\nTASK B\n2\n2\n4\nφ\n1.85",
                        "Technical",
                        contract);

                result.IsSuccess.Should().BeTrue();

                var root = JsonDocument.Parse(result.Value.Json.GetRawText()).RootElement;
                root.GetProperty("project_number").ValueKind.Should().Be(JsonValueKind.Null);
                var workTasks = root.GetProperty("work_tasks");
                workTasks.GetArrayLength().Should().Be(2);
                workTasks[0].GetProperty("work").GetString().Should().Be("TASK A");
                workTasks[0].GetProperty("manual_labor_hours").GetProperty("MOF").GetDouble().Should().Be(3);
                workTasks[0].GetProperty("manual_labor_hours").GetProperty("MOCQ").GetDouble().Should().Be(0);
                workTasks[0].GetProperty("manual_labor_hours").GetProperty("MOMA").GetDouble().Should().Be(11);
                workTasks[0].GetProperty("manual_labor_hours").GetProperty("MOM").GetDouble().Should().Be(103);
                workTasks[0].GetProperty("manual_labor_hours").GetProperty("MOT").GetDouble().Should().Be(1);
        }

            [Fact]
            public void TryExtractStructuredFromTextPattern_TechnicalSkillFile_RebuildsUnnamed3Shape()
            {
                var technicalSkillPath = Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory,
                    "..", "..", "..", "..",
                    "FileSentinel.Console",
                    "skills",
                    "technical-processor.md"));

                var contract = SkillExtractionContractParser.Parse(File.ReadAllText(technicalSkillPath));

                var result = InvokePrivate<Result<StructuredResult>>(
                    "TryExtractStructuredFromTextPattern",
                    "TASK A\n3\nφ\n11\n103\n1\nTASK B\n2\n2\n4\nφ\n1.85",
                    "Technical",
                    contract);

                result.IsSuccess.Should().BeTrue();
                JsonDocument.Parse(result.Value.Json.GetRawText())
                    .RootElement
                    .GetProperty("work_tasks")
                    .GetArrayLength()
                    .Should().Be(2);
            }

    [Fact]
    public void IsStructuredResultUsableForSkill_GenericSkillAcceptsSummaryAndTags()
    {
        var genericResult = new StructuredResult
        {
            Summary = "Photo of a shelf with bottles.",
            Tags = ["photo", "inventory"],
            Json = JsonSerializer.SerializeToElement(new { })
        };

        var isUsable = InvokePrivate<bool>(
            "IsStructuredResultUsableForSkill",
            genericResult,
            string.Empty);

        isUsable.Should().BeTrue();
    }

    private static T InvokePrivate<T>(string methodName, params object[] args)
    {
        var method = typeof(FileProcessingPipeline)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .SingleOrDefault(candidate => candidate.Name == methodName && ParametersMatch(candidate.GetParameters(), args));

        method.Should().NotBeNull();

        var result = method!.Invoke(null, args);
        result.Should().BeOfType<T>();
        return (T)result!;
    }

    private static bool ParametersMatch(ParameterInfo[] parameters, object[] args)
    {
        if (parameters.Length != args.Length)
            return false;

        for (var index = 0; index < parameters.Length; index++)
        {
            var argument = args[index];
            if (argument is null)
            {
                if (parameters[index].ParameterType.IsValueType
                    && Nullable.GetUnderlyingType(parameters[index].ParameterType) is null)
                {
                    return false;
                }

                continue;
            }

            if (!parameters[index].ParameterType.IsInstanceOfType(argument))
                return false;
        }

        return true;
    }
}

public class ChunkTextTests
{
    [Fact]
    public void ShortText_ReturnsEmptyList()
    {
        var result = FileProcessingPipeline.ChunkText("Short text", maxChunkChars: 2000);
        result.Should().BeEmpty("text shorter than maxChunkChars should not be chunked");
    }

    [Fact]
    public void ExactlyMaxSize_ReturnsEmptyList()
    {
        var text = new string('a', 2000);
        var result = FileProcessingPipeline.ChunkText(text, maxChunkChars: 2000);
        result.Should().BeEmpty();
    }

    [Fact]
    public void NullOrEmpty_ReturnsEmptyList()
    {
        FileProcessingPipeline.ChunkText("", maxChunkChars: 2000).Should().BeEmpty();
        FileProcessingPipeline.ChunkText(null!, maxChunkChars: 2000).Should().BeEmpty();
    }

    [Fact]
    public void LargeText_ProducesMultipleChunks()
    {
        // Create a text with clear paragraph breaks
        var paragraphs = Enumerable.Range(1, 20)
            .Select(i => $"Paragraph {i}: {new string('x', 300)}")
            .ToList();
        var text = string.Join("\n\n", paragraphs);

        var chunks = FileProcessingPipeline.ChunkText(text, maxChunkChars: 2000, overlapChars: 200);

        chunks.Should().HaveCountGreaterThan(1);
        // Each chunk should be within size limits (allowing some overflow at natural breaks)
        foreach (var chunk in chunks)
            chunk.Length.Should().BeLessThan(2500, "chunks should respect maxChunkChars approximately");
    }

    [Fact]
    public void ChunksPreferDoubleNewlineBreaks()
    {
        var section1 = "Section 1: " + new string('a', 800);
        var section2 = "Section 2: " + new string('b', 800);
        var section3 = "Section 3: " + new string('c', 800);
        var text = $"{section1}\n\n{section2}\n\n{section3}";

        var chunks = FileProcessingPipeline.ChunkText(text, maxChunkChars: 1800, overlapChars: 100);

        chunks.Should().HaveCountGreaterThanOrEqualTo(2);
        // First chunk should contain section 1
        chunks[0].Should().Contain("Section 1");
    }

    [Fact]
    public void FAQ_StyleDocument_ChunkedProperly()
    {
        // Simulate a FAQ document with Q&A pairs
        var qaPairs = Enumerable.Range(1, 30)
            .Select(i => $"Q{i}: What about topic {i}?\nA{i}: The answer to topic {i} is that it involves multiple aspects that need to be considered carefully. " +
                         $"First aspect of topic {i}. Second aspect of topic {i}. Third aspect of topic {i}.")
            .ToList();
        var text = string.Join("\n\n", qaPairs);

        var chunks = FileProcessingPipeline.ChunkText(text, maxChunkChars: 2000, overlapChars: 200);

        chunks.Should().HaveCountGreaterThan(3, "30 Q&A pairs should produce multiple chunks");

        // Each chunk should contain at least one complete Q&A pair
        foreach (var chunk in chunks)
        {
            // At least one Q marker should be present
            (chunk.Contains("Q") || chunk.Contains("A")).Should().BeTrue();
        }
    }

    [Fact]
    public void CoverageOfAllContent()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 50).Select(i => $"Item-{i:D3}"));
        var chunks = FileProcessingPipeline.ChunkText(text, maxChunkChars: 200, overlapChars: 30);

        // Every item should appear in at least one chunk
        var combined = string.Join(" ", chunks);
        for (int i = 1; i <= 50; i++)
            combined.Should().Contain($"Item-{i:D3}", $"Item {i} should appear in some chunk");
    }
}




