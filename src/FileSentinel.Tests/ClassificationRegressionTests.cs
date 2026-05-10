using System.Text.Json;
using FluentAssertions;
using FluentResults;
using NSubstitute;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Processing.Extractors;
using FileSentinel.Infrastructure.Rag;

namespace FileSentinel.Tests;

/// <summary>
/// Regression tests for the classification pipeline.
/// These tests exist specifically to prevent regressions where known document types
/// (Bills, Invoices, etc.) start being classified as Unknown.
/// 
/// The key invariant: if the LLM returns a type that matches or is a variant of
/// a loaded skill's documentType, the normalized type MUST match that skill — not "Unknown".
/// </summary>
public class ClassificationNormalizationTests
{
    private static readonly IReadOnlyList<string> StandardPreferredTypes = WellKnownDocumentTypes.All
        .Where(t => !string.Equals(t, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
        .ToList();

    // --- Exact match ---

    [Theory]
    [InlineData("Bill", "Bill")]
    [InlineData("Invoice", "Invoice")]
    [InlineData("Receipt", "Receipt")]
    [InlineData("Resume", "Resume")]
    [InlineData("Contract", "Contract")]
    [InlineData("Report", "Report")]
    [InlineData("Letter", "Letter")]
    [InlineData("Recipe", "Recipe")]
    [InlineData("Whitepaper", "Whitepaper")]
    [InlineData("Manual", "Manual")]
    [InlineData("Medical", "Medical")]
    [InlineData("Academic", "Academic")]
    [InlineData("Financial", "Financial")]
    [InlineData("Personal", "Personal")]
    [InlineData("Technical", "Technical")]
    [InlineData("Correspondence", "Correspondence")]
    public void NormalizeDocumentType_ExactMatch_ReturnsExactType(string rawType, string expected)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType, StandardPreferredTypes);
        result.Should().Be(expected);
    }

    // --- Case-insensitive match ---

    [Theory]
    [InlineData("bill", "Bill")]
    [InlineData("BILL", "Bill")]
    [InlineData("invoice", "Invoice")]
    [InlineData("INVOICE", "Invoice")]
    [InlineData("resume", "Resume")]
    [InlineData("receipt", "Receipt")]
    public void NormalizeDocumentType_CaseInsensitive_ReturnsCanonicalType(string rawType, string expected)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType, StandardPreferredTypes);
        result.Should().Be(expected);
    }

    // --- LLM variant types that should normalize to preferred types ---

    [Theory]
    [InlineData("utility-bill", "Bill")]
    [InlineData("Utility Bill", "Bill")]
    [InlineData("electricity-bill", "Bill")]
    [InlineData("water bill", "Bill")]
    [InlineData("gas-bill", "Bill")]
    [InlineData("phone_bill", "Bill")]
    [InlineData("service-invoice", "Invoice")]
    [InlineData("commercial invoice", "Invoice")]
    [InlineData("purchase-receipt", "Receipt")]
    [InlineData("sales receipt", "Receipt")]
    [InlineData("medical-report", "Report")]
    [InlineData("financial-report", "Report")]
    [InlineData("technical-manual", "Manual")]
    [InlineData("user manual", "Manual")]
    public void NormalizeDocumentType_LlmVariant_NormalizesToPreferredType(string rawType, string expected)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType, StandardPreferredTypes);
        result.Should().Be(expected, because: $"'{rawType}' should normalize to '{expected}'");
    }

    // --- Unknown handling ---

    [Theory]
    [InlineData("Unknown")]
    [InlineData("unknown")]
    [InlineData("UNKNOWN")]
    public void NormalizeDocumentType_Unknown_ReturnsUnknown(string rawType)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType, StandardPreferredTypes);
        result.Should().Be(WellKnownDocumentTypes.Unknown);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void NormalizeDocumentType_EmptyOrNull_ReturnsUnknown(string? rawType)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType!, StandardPreferredTypes);
        result.Should().Be(WellKnownDocumentTypes.Unknown);
    }

    // --- Novel types get PascalCase ---

    [Theory]
    [InlineData("tax-return", "TaxReturn")]
    [InlineData("meeting notes", "MeetingNotes")]
    [InlineData("project_proposal", "ProjectProposal")]
    [InlineData("SPECIFICATION", "Specification")]
    public void NormalizeDocumentType_NovelType_ReturnsPascalCase(string rawType, string expected)
    {
        var result = FileProcessingPipeline.NormalizeDocumentType(rawType, StandardPreferredTypes);
        result.Should().Be(expected);
    }

    // --- GetRawClassificationType ---

    [Fact]
    public void GetRawClassificationType_PrefersType_WhenNotUnknown()
    {
        var result = new ClassificationResult { Type = "Bill", DocumentType = "Invoice" };
        var raw = FileProcessingPipeline.GetRawClassificationType(result);
        raw.Should().Be("Bill");
    }

    [Fact]
    public void GetRawClassificationType_FallsBackToDocumentType_WhenTypeIsUnknown()
    {
        var result = new ClassificationResult { Type = WellKnownDocumentTypes.Unknown, DocumentType = "Bill" };
        var raw = FileProcessingPipeline.GetRawClassificationType(result);
        raw.Should().Be("Bill");
    }

    [Fact]
    public void GetRawClassificationType_FallsBackToDocumentType_WhenTypeIsEmpty()
    {
        var result = new ClassificationResult { Type = "", DocumentType = "Invoice" };
        var raw = FileProcessingPipeline.GetRawClassificationType(result);
        raw.Should().Be("Invoice");
    }

    [Fact]
    public void GetRawClassificationType_ReturnsUnknown_WhenBothEmpty()
    {
        var result = new ClassificationResult { Type = WellKnownDocumentTypes.Unknown, DocumentType = null };
        var raw = FileProcessingPipeline.GetRawClassificationType(result);
        raw.Should().Be(WellKnownDocumentTypes.Unknown);
    }
}

/// <summary>
/// Tests that BuildClassificationCategories() correctly constructs the classification
/// prompt from loaded skills WITHOUT including Unknown as a valid classification option.
/// This is the test that would have caught the "everything classified as Unknown" regression.
/// </summary>
public class ClassificationCategoriesTests
{
    private readonly ISkillRegistry _skillRegistry;

    public ClassificationCategoriesTests()
    {
        _skillRegistry = Substitute.For<ISkillRegistry>();
    }

    private FileProcessingPipeline CreatePipeline()
    {
        var extractors = new List<IContentExtractor>();
        var detector = Substitute.For<IFileTypeDetector>();
        var llm = Substitute.For<ILlmService>();
        var embedding = Substitute.For<IEmbeddingService>();
        var vectorStore = Substitute.For<IVectorStore>();
        var repository = Substitute.For<IProcessedFileRepository>();

        var watcherOptions = Options.Create(new WatcherOptions
        {
            SourceFolder = Path.GetTempPath()
        });

        return new FileProcessingPipeline(
            detector, extractors, llm, embedding, vectorStore,
            _skillRegistry, repository,
            new SmartChunkingService(llm, NullLogger<SmartChunkingService>.Instance),
            new VisionQAExtractor(llm, NullLogger<VisionQAExtractor>.Instance),
            watcherOptions,
            new WatcherRuntimeState(),
            Options.Create(new ProcessingOptions()),
            new PipelineMetrics(),
            NullLogger<FileProcessingPipeline>.Instance);
    }

    [Fact]
    public void BuildClassificationCategories_NeverIncludesUnknown()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor", "invoice-processor"]);
        _skillRegistry.GetSkillInfo("bill-processor")
            .Returns(("Extracts utility bill data", (IReadOnlyList<string>)["Bill"]));
        _skillRegistry.GetSkillInfo("invoice-processor")
            .Returns(("Extracts invoice data", (IReadOnlyList<string>)["Invoice"]));

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        categories.Should().NotContain(c =>
            string.Equals(c.Type, "Unknown", StringComparison.OrdinalIgnoreCase),
            because: "Unknown should NEVER be listed as a valid classification type — it biases the LLM");
    }

    [Fact]
    public void BuildClassificationCategories_IncludesSkillTypes_WithSkillDescriptions()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor"]);
        _skillRegistry.GetSkillInfo("bill-processor")
            .Returns(("Extracts utility bill data", (IReadOnlyList<string>)["Bill"]));

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        categories.Should().Contain(c => c.Type == "Bill" && c.Description == "Extracts utility bill data");
    }

    [Fact]
    public void BuildClassificationCategories_IncludesWellKnownTypes_NotCoveredBySkills()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor"]);
        _skillRegistry.GetSkillInfo("bill-processor")
            .Returns(("Bill skill", (IReadOnlyList<string>)["Bill"]));

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        var types = categories.Select(c => c.Type).ToList();
        types.Should().Contain("Invoice", because: "WellKnown types not covered by skills should be included");
        types.Should().Contain("Resume");
        types.Should().Contain("Receipt");
    }

    [Fact]
    public void BuildClassificationCategories_SkillDescriptionWins_OverWellKnownDefault()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor"]);
        _skillRegistry.GetSkillInfo("bill-processor")
            .Returns(("Extracts utility bill data", (IReadOnlyList<string>)["Bill"]));

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        var bill = categories.First(c => c.Type == "Bill");
        bill.Description.Should().Be("Extracts utility bill data",
            because: "skill description should override the generic 'Bill documents' fallback");
    }

    [Fact]
    public void BuildClassificationCategories_FiltersDocumentClassifierSkill()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["document-classifier", "bill-processor"]);
        _skillRegistry.GetSkillInfo("bill-processor")
            .Returns(("Bill skill", (IReadOnlyList<string>)["Bill"]));
        // document-classifier should be filtered — GetSkillInfo should NOT be called for it

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        _skillRegistry.DidNotReceive().GetSkillInfo("document-classifier");
    }

    [Fact]
    public void BuildClassificationCategories_NoSkills_FallsBackToWellKnownTypes()
    {
        _skillRegistry.GetLoadedSkillNames().Returns([]);

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        var types = categories.Select(c => c.Type).ToList();
        foreach (var wellKnown in WellKnownDocumentTypes.All)
        {
            types.Should().Contain(wellKnown);
        }
    }

    [Fact]
    public void BuildClassificationCategories_CustomSkillType_IncludedAlongsideWellKnown()
    {
        _skillRegistry.GetLoadedSkillNames().Returns(["declaration-processor"]);
        _skillRegistry.GetSkillInfo("declaration-processor")
            .Returns(("Portuguese school declarations", (IReadOnlyList<string>)["Declaration"]));

        var pipeline = CreatePipeline();
        var categories = pipeline.BuildClassificationCategories();

        var types = categories.Select(c => c.Type).ToList();
        types.Should().Contain("Declaration", because: "custom skill types should be included");
        types.Should().Contain("Bill", because: "WellKnown types should also be included");
    }
}

/// <summary>
/// End-to-end regression tests that run the full pipeline classification flow.
/// These verify that specific document types are correctly classified and routed
/// to their skills — the exact scenario that regressed.
/// </summary>
public class ClassificationPipelineRegressionTests
{
    private readonly IFileTypeDetector _detector;
    private readonly ILlmService _llm;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectorStore;
    private readonly ISkillRegistry _skillRegistry;
    private readonly IProcessedFileRepository _repository;

    public ClassificationPipelineRegressionTests()
    {
        _detector = Substitute.For<IFileTypeDetector>();
        _llm = Substitute.For<ILlmService>();
        _embedding = Substitute.For<IEmbeddingService>();
        _vectorStore = Substitute.For<IVectorStore>();
        _skillRegistry = Substitute.For<ISkillRegistry>();
        _repository = Substitute.For<IProcessedFileRepository>();
    }

    private FileProcessingPipeline CreatePipeline(IContentExtractor extractor)
    {
        var watcherOptions = Options.Create(new WatcherOptions
        {
            SourceFolder = Path.GetTempPath(),
            ProcessedFolder = "_processed",
            FailedFolder = "_failed",
            KeepFilesInPlace = true
        });

        return new FileProcessingPipeline(
            _detector, [extractor], _llm, _embedding, _vectorStore,
            _skillRegistry, _repository,
            new SmartChunkingService(_llm, NullLogger<SmartChunkingService>.Instance),
            new VisionQAExtractor(_llm, NullLogger<VisionQAExtractor>.Instance),
            watcherOptions,
            new WatcherRuntimeState(),
            Options.Create(new ProcessingOptions()),
            new PipelineMetrics(),
            NullLogger<FileProcessingPipeline>.Instance);
    }

    private void SetupCommonMocks(IContentExtractor textExtractor, string tempFile, string content)
    {
        _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult((FileCategory.Text, "text/plain")));
        textExtractor.SupportedCategory.Returns(FileCategory.Text);
        textExtractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Ok(content)));

        _llm.GenerateJsonAsync<StructuredResult>(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Ok(new StructuredResult
            {
                Summary = "Test summary",
                Tags = ["test"],
                Json = JsonDocument.Parse("{}").RootElement
            })));

        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Ok(new float[384])));

        _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));
        _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Ok()));
    }

    /// <summary>
    /// REGRESSION TEST: Bills must be classified as "Bill", not "Unknown".
    /// This is the exact scenario that broke: the LLM returned "Bill" but
    /// it was being overridden to "Unknown" due to the document-classifier skill.
    /// </summary>
    [Fact]
    public async Task ProcessFile_BillContent_ClassifiedAsBill_NotUnknown()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_bill_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "EDP Comercial - Fatura de Eletricidade\nNIF: 123456789\nTotal: 85.30€");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            SetupCommonMocks(extractor, tempFile, "EDP Comercial - Fatura de Eletricidade\nNIF: 123456789\nTotal: 85.30€");

            _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor", "invoice-processor"]);
            _skillRegistry.GetSkillInfo("bill-processor")
                .Returns(("Extracts utility bill data", (IReadOnlyList<string>)["Bill"]));
            _skillRegistry.GetSkillInfo("invoice-processor")
                .Returns(("Extracts invoice data", (IReadOnlyList<string>)["Invoice"]));
            _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");
            _skillRegistry.GetSkillInstructionsAsync("bill-processor", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>("Extract utility bill fields"));

            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "Bill",
                    Confidence = 0.92,
                    Reasoning = "Contains electricity bill data"
                })));

            var pipeline = CreatePipeline(extractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Bill",
                because: "a document classified as Bill by the LLM must remain Bill, not Unknown");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    /// <summary>
    /// REGRESSION TEST: When LLM returns a variant like "utility-bill",
    /// it must normalize to the preferred "Bill" type.
    /// </summary>
    [Fact]
    public async Task ProcessFile_LlmReturnsVariantType_NormalizesToPreferred()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_utilbill_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "Water utility charges - Account 12345");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            SetupCommonMocks(extractor, tempFile, "Water utility charges - Account 12345");

            _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor"]);
            _skillRegistry.GetSkillInfo("bill-processor")
                .Returns(("Extracts utility bill data", (IReadOnlyList<string>)["Bill"]));
            _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");
            _skillRegistry.GetSkillInstructionsAsync("bill-processor", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>("Extract bill fields"));

            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "utility-bill",
                    Confidence = 0.88,
                    Reasoning = "Water charges"
                })));

            var pipeline = CreatePipeline(extractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Bill",
                because: "'utility-bill' should normalize to 'Bill'");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    /// <summary>
    /// REGRESSION TEST: When LLM returns type via documentType field (not type field),
    /// the pipeline must still use it correctly.
    /// </summary>
    [Fact]
    public async Task ProcessFile_LlmReturnsDocumentTypeField_UsedAsClassification()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_doctype_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "Invoice #12345 - Consulting Services - Total: $5,000");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            SetupCommonMocks(extractor, tempFile, "Invoice #12345 - Consulting Services - Total: $5,000");

            _skillRegistry.GetLoadedSkillNames().Returns(["invoice-processor"]);
            _skillRegistry.GetSkillInfo("invoice-processor")
                .Returns(("Invoice extraction", (IReadOnlyList<string>)["Invoice"]));
            _skillRegistry.GetSkillNameForDocumentType("Invoice").Returns("invoice-processor");
            _skillRegistry.GetSkillInstructionsAsync("invoice-processor", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>("Extract invoice fields"));

            // LLM returns type in documentType field, not type field
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = WellKnownDocumentTypes.Unknown,
                    DocumentType = "Invoice",
                    Confidence = 0.90,
                    Reasoning = "Contains invoice number and total"
                })));

            var pipeline = CreatePipeline(extractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Invoice",
                because: "when Type is Unknown but DocumentType has a value, DocumentType should be used");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessFile_SparseImageText_DowngradesHallucinatedBillToPhoto()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_sparse_photo_{Guid.NewGuid()}.jpg");
        await File.WriteAllTextAsync(tempFile, "12345 67890 REF A1B2");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Image, "image/jpeg")));
            extractor.SupportedCategory.Returns(FileCategory.Image);
            extractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok("12345 67890 REF A1B2")));

            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new StructuredResult
                {
                    Summary = "Photo with visible identifiers.",
                    Tags = ["photo"],
                    Json = JsonDocument.Parse("{}").RootElement
                })));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));
            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "Bill",
                    Confidence = 0.95,
                    Reasoning = "Contains numeric identifiers"
                })));

            var pipeline = CreatePipeline(extractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Photo");
            result.Value.ClassificationConfidence.Should().BeLessThanOrEqualTo(0.6);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task ProcessFile_ShortTechnicalImageText_PreservesTechnicalClassification()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_sparse_technical_{Guid.NewGuid()}.jpg");
        var content = "CAP4.1 MOF MOCQ MOMA MOM MOT 2025/085";
        await File.WriteAllTextAsync(tempFile, content);

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            _detector.DetectAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Image, "image/jpeg")));
            extractor.SupportedCategory.Returns(FileCategory.Image);
            extractor.ExtractAsync(tempFile, Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(content)));

            _llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new StructuredResult
                {
                    Summary = "Technical table fragment.",
                    Tags = ["technical"],
                    Json = JsonDocument.Parse("{}").RootElement
                })));

            _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new float[384])));

            _repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(callInfo => Task.FromResult(callInfo.Arg<ProcessedFile>()));
            _repository.UpdateAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok()));

            _skillRegistry.GetLoadedSkillNames().Returns(["technical-processor"]);
            _skillRegistry.GetSkillInfo("technical-processor")
                .Returns(("Technical labor tables", (IReadOnlyList<string>)["Technical"]));
            _skillRegistry.GetSkillNameForDocumentType("Technical").Returns("technical-processor");
            _skillRegistry.GetSkillInstructionsAsync("technical-processor", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>("manual_labor_hours"));

            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "Technical",
                    Confidence = 0.98,
                    Reasoning = "Contains MO columns and CAP row labels"
                })));

            var pipeline = CreatePipeline(extractor);
            var result = await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            result.IsSuccess.Should().BeTrue();
            result.Value.DocumentType.Should().Be("Technical");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    /// <summary>
    /// REGRESSION TEST: Classification prompt must include skill-specific descriptions,
    /// not generic "X documents" text, and must NOT include Unknown.
    /// </summary>
    [Fact]
    public async Task ProcessFile_ClassificationPrompt_UsesSkillDescriptions_NotGenericText()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_prompt_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "Some document content for classification");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            SetupCommonMocks(extractor, tempFile, "Some document content for classification");

            _skillRegistry.GetLoadedSkillNames().Returns(["bill-processor", "declaration-processor"]);
            _skillRegistry.GetSkillInfo("bill-processor")
                .Returns(("Extracts utility bill data including provider, amount, period",
                    (IReadOnlyList<string>)["Bill"]));
            _skillRegistry.GetSkillInfo("declaration-processor")
                .Returns(("Portuguese school equipment damage declarations",
                    (IReadOnlyList<string>)["Declaration"]));

            string? capturedPrompt = null;
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Do<string>(p => capturedPrompt = p),
                    Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "Bill",
                    Confidence = 0.85,
                    Reasoning = "test"
                })));
            _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");

            var pipeline = CreatePipeline(extractor);
            await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            capturedPrompt.Should().NotBeNull();

            // Skill descriptions must be in the prompt
            capturedPrompt.Should().Contain("Extracts utility bill data including provider, amount, period");
            capturedPrompt.Should().Contain("Portuguese school equipment damage declarations");
            capturedPrompt.Should().Contain("Declaration");

            // Unknown must NOT be listed as a classification option
            capturedPrompt.Should().NotContain("- **Unknown**",
                because: "Unknown as a classification option biases the LLM");

            // Preferred types list must include skill types
            capturedPrompt.Should().Contain("Bill");
            capturedPrompt.Should().Contain("Declaration");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    /// <summary>
    /// REGRESSION TEST: When document-classifier skill is loaded alongside other skills,
    /// it must be filtered from classification categories. Its documentTypes should NOT
    /// pollute the classification prompt.
    /// </summary>
    [Fact]
    public async Task ProcessFile_DocumentClassifierSkill_FilteredFromCategories()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"test_filter_{Guid.NewGuid()}.txt");
        await File.WriteAllTextAsync(tempFile, "Test content");

        try
        {
            var extractor = Substitute.For<IContentExtractor>();
            SetupCommonMocks(extractor, tempFile, "Test content");

            _skillRegistry.GetLoadedSkillNames().Returns(["document-classifier", "bill-processor"]);
            // document-classifier has no types (after fix) but even if it did, it should be filtered
            _skillRegistry.GetSkillInfo("document-classifier")
                .Returns(("General classifier", (IReadOnlyList<string>)Array.Empty<string>()));
            _skillRegistry.GetSkillInfo("bill-processor")
                .Returns(("Bill extraction", (IReadOnlyList<string>)["Bill"]));

            string? capturedPrompt = null;
            _llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Do<string>(p => capturedPrompt = p),
                    Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = "Bill",
                    Confidence = 0.90,
                    Reasoning = "test"
                })));
            _skillRegistry.GetSkillNameForDocumentType("Bill").Returns("bill-processor");

            var pipeline = CreatePipeline(extractor);
            await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            capturedPrompt.Should().NotBeNull();
            capturedPrompt.Should().NotContain("General classifier",
                because: "document-classifier skill must be filtered from classification prompt");
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}


