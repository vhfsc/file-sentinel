using FluentAssertions;
using FluentResults;
using NSubstitute;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Processing;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Rag;
using FileSentinel.Infrastructure.Skills;
using FileSentinel.Infrastructure.Webhooks;

namespace FileSentinel.Tests;

public class SkillRegistryTests
{
    private FileSkillRegistry CreateRegistry(string skillsDir)
    {
        var options = Options.Create(new ProcessingOptions
        {
            SkillsDirectory = skillsDir
        });
        return new FileSkillRegistry(options, NullLogger<FileSkillRegistry>.Instance);
    }

    [Fact]
    public void LoadSkills_ValidSkillFile_RegistersSkill()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var skillContent = """
                ---
                name: test-processor
                description: Test processor
                documentTypes:
                  - TestDoc
                ---

                # Test Processor
                Extract test fields.
                """;
            File.WriteAllText(Path.Combine(tempDir, "test-processor.md"), skillContent);

            var registry = CreateRegistry(tempDir);

            registry.GetLoadedSkillNames().Should().Contain("test-processor");
            registry.GetSkillNameForDocumentType("TestDoc").Should().Be("test-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void LoadSkills_MultipleDocumentTypes_MapsAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var skillContent = """
                ---
                name: invoice-processor
                documentTypes:
                  - Invoice
                  - Receipt
                ---

                # Invoice Processor
                """;
            File.WriteAllText(Path.Combine(tempDir, "invoice-processor.md"), skillContent);

            var registry = CreateRegistry(tempDir);

            registry.GetSkillNameForDocumentType("Invoice").Should().Be("invoice-processor");
            registry.GetSkillNameForDocumentType("Receipt").Should().Be("invoice-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetSkillNameForDocumentType_CaseInsensitive()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var skillContent = """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---

                # Bill Processor
                """;
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), skillContent);

            var registry = CreateRegistry(tempDir);

            registry.GetSkillNameForDocumentType("Bill").Should().Be("bill-processor");
            registry.GetSkillNameForDocumentType("bill").Should().Be("bill-processor");
            registry.GetSkillNameForDocumentType("BILL").Should().Be("bill-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ResolveCanonicalDocumentType_TokenizedAlias_ReturnsExistingType()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "technical-processor.md"), """
                ---
                name: technical-processor
                documentTypes:
                  - Technical
                ---
                # Technical Processor
                """);

            var registry = CreateRegistry(tempDir);

            SkillDocumentTypeResolver.ResolveCanonicalDocumentType(registry, "Technical document")
                .Should().Be("Technical");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetSkillNameForDocumentType_UnknownType_ReturnsNull()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var registry = CreateRegistry(tempDir);
            registry.GetSkillNameForDocumentType("UnknownType").Should().BeNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task GetSkillInstructionsAsync_ExistingSkill_ReturnsInstructions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var skillContent = """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---

                # Bill Processor
                Extract billing fields.
                
                ## Required Fields
                - **provider_name**: Provider name
                - **total_amount**: Total amount
                """;
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), skillContent);

            var registry = CreateRegistry(tempDir);
            var instructions = await registry.GetSkillInstructionsAsync("bill-processor");

            instructions.Should().NotBeNull();
            instructions.Should().Contain("provider_name");
            instructions.Should().Contain("total_amount");
            instructions.Should().Contain("Bill Processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task GetSkillInstructionsAsync_NonexistentSkill_ReturnsNull()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var registry = CreateRegistry(tempDir);
            var instructions = await registry.GetSkillInstructionsAsync("nonexistent-processor");
            instructions.Should().BeNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task SaveSkillAsync_NewSkill_RegistersAndPersists()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var registry = CreateRegistry(tempDir);

            var newSkill = """
                ---
                name: custom-processor
                documentTypes:
                  - CustomDoc
                ---

                # Custom Processor
                Extract custom fields.
                """;

            await registry.SaveSkillAsync("custom-processor.md", newSkill);

            // Verify it's registered
            registry.GetSkillNameForDocumentType("CustomDoc").Should().Be("custom-processor");

            // Verify file was written
            File.Exists(Path.Combine(tempDir, "custom-processor.md")).Should().BeTrue();

            // Verify instructions can be retrieved
            var instructions = await registry.GetSkillInstructionsAsync("custom-processor");
            instructions.Should().Contain("Custom Processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void LoadSkills_InvalidYaml_SkipsGracefully()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // Invalid YAML - no name field
            var invalidSkill = """
                ---
                description: No name field
                ---

                # No Name
                """;
            File.WriteAllText(Path.Combine(tempDir, "invalid.md"), invalidSkill);

            // Valid skill
            var validSkill = """
                ---
                name: valid-processor
                documentTypes:
                  - ValidDoc
                ---

                # Valid Processor
                """;
            File.WriteAllText(Path.Combine(tempDir, "valid.md"), validSkill);

            var registry = CreateRegistry(tempDir);

            registry.GetLoadedSkillNames().Should().Contain("valid-processor");
            registry.GetLoadedSkillNames().Should().HaveCount(1);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void LoadSkills_EmptyDirectory_LoadsNoSkills()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var registry = CreateRegistry(tempDir);
            registry.GetLoadedSkillNames().Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void LoadSkills_NonexistentDirectory_HandlesGracefully()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_nonexist_{Guid.NewGuid()}");

        var registry = CreateRegistry(tempDir);
        registry.GetLoadedSkillNames().Should().BeEmpty();
    }

    [Fact]
    public async Task SaveSkillAsync_OverwritesExisting_UpdatesTypeMap()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var original = """
                ---
                name: test-processor
                documentTypes:
                  - TypeA
                ---

                Original instructions
                """;
            File.WriteAllText(Path.Combine(tempDir, "test-processor.md"), original);

            var registry = CreateRegistry(tempDir);
            registry.GetSkillNameForDocumentType("TypeA").Should().Be("test-processor");

            // Now overwrite with different doc types
            var updated = """
                ---
                name: test-processor
                documentTypes:
                  - TypeA
                  - TypeB
                ---

                Updated instructions with more fields
                """;
            await registry.SaveSkillAsync("test-processor.md", updated);

            registry.GetSkillNameForDocumentType("TypeA").Should().Be("test-processor");
            registry.GetSkillNameForDocumentType("TypeB").Should().Be("test-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    private FileSkillRegistry CreateRegistryWithDisabledSkills(string skillsDir, string[] disabledSkills)
    {
        var options = Options.Create(new ProcessingOptions
        {
            SkillsDirectory = skillsDir,
            DisabledSkills = disabledSkills
        });
        return new FileSkillRegistry(options, NullLogger<FileSkillRegistry>.Instance);
    }

    [Fact]
    public void DisabledSkills_ExcludedFromLoadedNames()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---
                # Bill Processor
                """);
            File.WriteAllText(Path.Combine(tempDir, "invoice-processor.md"), """
                ---
                name: invoice-processor
                documentTypes:
                  - Invoice
                ---
                # Invoice Processor
                """);

            var registry = CreateRegistryWithDisabledSkills(tempDir, ["bill-processor"]);

            registry.GetLoadedSkillNames().Should().NotContain("bill-processor");
            registry.GetLoadedSkillNames().Should().Contain("invoice-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetAllSkillNames_IncludesDisabledSkills()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---
                # Bill Processor
                """);

            var registry = CreateRegistryWithDisabledSkills(tempDir, ["bill-processor"]);

            registry.GetAllSkillNames().Should().Contain("bill-processor");
            registry.GetLoadedSkillNames().Should().NotContain("bill-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void IsSkillDisabled_ReturnsCorrectState()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---
                # Bill Processor
                """);

            var registry = CreateRegistryWithDisabledSkills(tempDir, ["bill-processor"]);

            registry.IsSkillDisabled("bill-processor").Should().BeTrue();
            registry.IsSkillDisabled("nonexistent").Should().BeFalse();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetSkillNameForDocumentType_DisabledSkill_ReturnsNull()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---
                # Bill Processor
                """);

            var registry = CreateRegistryWithDisabledSkills(tempDir, ["bill-processor"]);

            registry.GetSkillNameForDocumentType("Bill").Should().BeNull();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetSkillInfo_ReturnsDescriptionAndDocTypes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill-processor.md"), """
                ---
                name: bill-processor
                description: Extracts utility bill data
                documentTypes:
                  - Bill
                  - Utility
                ---
                # Bill Processor
                """);

            var registry = CreateRegistry(tempDir);
            var (desc, types) = registry.GetSkillInfo("bill-processor");

            desc.Should().Be("Extracts utility bill data");
            types.Should().Contain("Bill");
            types.Should().Contain("Utility");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void GetSkillInfo_NonexistentSkill_ReturnsEmpty()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var registry = CreateRegistry(tempDir);
            var (desc, types) = registry.GetSkillInfo("nonexistent");

            desc.Should().BeEmpty();
            types.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

public class SkillFrontmatterSanitizationTests
{
    [Fact]
    public void SanitizeSkillFrontmatter_RemovesExtraYamlKeys()
    {
        // Simulate what the LLM might generate with extra keys in frontmatter
        var badSkill = """
            ---
            name: declaration-processor
            description: Processes declarations
            documentTypes:
              - Declaration
            required:
              - entity_name
              - date
            optional:
              - notes
            extractionRules:
              - language: Portuguese
            outputFormat:
              entity_name: string
            ---

            # Declaration Processor
            Extract declaration fields.
            """;

        var sanitized = InvokeSanitize(badSkill);

        // Should keep only name, description, documentTypes
        sanitized.Should().Contain("name: declaration-processor");
        sanitized.Should().Contain("description: Processes declarations");
        sanitized.Should().Contain("- Declaration");

        // Should NOT have extra keys in frontmatter
        var endMarker = sanitized.IndexOf("---", 3);
        var frontmatter = sanitized[..endMarker];
        frontmatter.Should().NotContain("required:");
        frontmatter.Should().NotContain("optional:");
        frontmatter.Should().NotContain("extractionRules:");
        frontmatter.Should().NotContain("outputFormat:");

        // Body should be preserved
        sanitized.Should().Contain("# Declaration Processor");
    }

    [Fact]
    public void SanitizeSkillFrontmatter_PreservesValidFrontmatter()
    {
        var goodSkill = """
            ---
            name: bill-processor
            description: Extracts bill data
            documentTypes:
              - Bill
            version: 20260419
            ---

            # Bill Processor
            """;

        var sanitized = InvokeSanitize(goodSkill);

        sanitized.Should().Contain("name: bill-processor");
        sanitized.Should().Contain("description: Extracts bill data");
        sanitized.Should().Contain("- Bill");
        sanitized.Should().Contain("version: 20260419");
        sanitized.Should().Contain("# Bill Processor");
    }

    private static string InvokeSanitize(string content)
    {
        // Use reflection to call the private static method
        var method = typeof(LearningService).GetMethod(
            "SanitizeSkillFrontmatter",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return (string)method!.Invoke(null, [content])!;
    }
}

public class LearningServiceSkillGuardTests
{
    [Fact]
    public async Task AutoCreateSkillFromExtractionAsync_AliasOfExistingType_SkipsCreation()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_auto_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "technical-processor.md"), """
                ---
                name: technical-processor
                description: Technical docs
                documentTypes:
                  - Technical
                ---

                # Technical Processor
                """);

            var registry = new FileSkillRegistry(
                Options.Create(new ProcessingOptions { SkillsDirectory = tempDir }),
                NullLogger<FileSkillRegistry>.Instance);
            var repository = Substitute.For<IProcessedFileRepository>();
            var llm = Substitute.For<ILlmService>();
            var learning = new LearningService(repository, registry, llm, NullLogger<LearningService>.Instance);

            var processedFile = new ProcessedFile
            {
                OriginalFileName = "tech.png",
                OriginalFilePath = Path.Combine(tempDir, "tech.png"),
                FileCategory = FileCategory.Image,
                DocumentType = "Technical document",
                Summary = "Technical work report",
                StructuredDataJson = "{\"project_number\":\"2025/085\"}",
                Tags = [new FileTag { Name = "technical" }]
            };

            var created = await learning.AutoCreateSkillFromExtractionAsync(processedFile);

            created.Should().BeFalse();
            llm.ReceivedCalls().Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

public class FileStoredSideEffectHandlerTests
{
    [Fact]
    public async Task Handle_AliasOfExistingType_UsesCanonicalSkillAndSkipsAutoCreate()
    {
        var processedFile = new ProcessedFile
        {
            Id = Guid.NewGuid(),
            OriginalFileName = "tech.png",
            OriginalFilePath = "C:\\temp\\tech.png",
            DocumentType = "Technical document",
            FileCategory = FileCategory.Image,
            StructuredDataJson = "{\"project_number\":\"2025/085\"}"
        };

        var repository = Substitute.For<IProcessedFileRepository>();
        repository.GetByIdAsync(processedFile.Id, Arg.Any<CancellationToken>())
            .Returns(processedFile);

        var learningService = Substitute.For<ILearningService>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        skillRegistry.GetAllSkillNames().Returns(["technical-processor"]);
        skillRegistry.GetSkillInfo("technical-processor").Returns(("Technical docs", new[] { "Technical" }));
        skillRegistry.GetSkillNameForDocumentType("Technical").Returns("technical-processor");
        skillRegistry.GetSkillNameForDocumentType("Technical document").Returns((string?)null);

        var webhookService = new WebhookService(
            Options.Create(new WebhookOptions()),
            NullLogger<WebhookService>.Instance);

        var handler = new FileStoredSideEffectHandler(
            repository,
            webhookService,
            learningService,
            skillRegistry,
            NullLogger<FileStoredSideEffectHandler>.Instance);

        await handler.Handle(
            new FileStoredEvent(Guid.NewGuid(), processedFile.Id, processedFile.OriginalFilePath),
            CancellationToken.None);

        await learningService.Received(1).LearnFromSuccessfulProcessingAsync(
            "Technical",
            processedFile.StructuredDataJson,
            Arg.Any<CancellationToken>());
        await learningService.DidNotReceive().AutoCreateSkillFromExtractionAsync(
            Arg.Any<ProcessedFile>(),
            Arg.Any<CancellationToken>());
    }
}

public class LearningServiceCanonicalTypeTests
{
    [Fact]
    public async Task LearnFromSuccessfulProcessingAsync_AliasType_UsesCanonicalSkillLookup()
    {
        var repository = Substitute.For<IProcessedFileRepository>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        var llm = Substitute.For<ILlmService>();
        var logger = NullLogger<LearningService>.Instance;

        skillRegistry.GetAllSkillNames().Returns(["technical-processor"]);
        skillRegistry.GetSkillInfo("technical-processor").Returns(("Technical docs", new[] { "Technical" }));
        skillRegistry.GetSkillNameForDocumentType("Technical document").Returns((string?)null);
        skillRegistry.GetSkillNameForDocumentType("Technical").Returns("technical-processor");
        skillRegistry.GetSkillInstructionsAsync("technical-processor", Arg.Any<CancellationToken>())
            .Returns("# Technical\n\n## REQUIRED FIELDS\n- **project_number**");

        var learningService = new LearningService(repository, skillRegistry, llm, logger);

        await learningService.LearnFromSuccessfulProcessingAsync(
            "Technical document",
            "{\"project_number\":\"2025/085\"}",
            CancellationToken.None);

        await skillRegistry.Received(1).GetSkillInstructionsAsync(
            "technical-processor",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SuggestImprovedTagsAsync_AliasType_UsesCanonicalSkillContext()
    {
        var repository = Substitute.For<IProcessedFileRepository>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        var llm = Substitute.For<ILlmService>();
        var logger = NullLogger<LearningService>.Instance;

        skillRegistry.GetAllSkillNames().Returns(["technical-processor"]);
        skillRegistry.GetSkillInfo("technical-processor").Returns(("Technical docs", new[] { "Technical" }));
        skillRegistry.GetSkillNameForDocumentType("Technical document").Returns((string?)null);
        skillRegistry.GetSkillNameForDocumentType("Technical").Returns("technical-processor");
        skillRegistry.GetSkillInstructionsAsync("technical-processor", Arg.Any<CancellationToken>())
            .Returns("# Technical\n\n## REQUIRED FIELDS\n- **project_number**");
        llm.GenerateAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<float>(),
                Arg.Any<CancellationToken>())
            .Returns(Result.Ok("[\"technical\",\"project-number\"]"));

        var learningService = new LearningService(repository, skillRegistry, llm, logger);
        var file = new ProcessedFile
        {
            Id = Guid.NewGuid(),
            OriginalFileName = "tech.png",
            OriginalFilePath = "C:\\temp\\tech.png",
            DocumentType = "Technical document",
            FileCategory = FileCategory.Image,
            Summary = "Electrical works table",
            StructuredDataJson = "{\"project_number\":\"2025/085\"}",
            Tags = []
        };

        var tags = await learningService.SuggestImprovedTagsAsync(file, CancellationToken.None);

        tags.Should().BeEquivalentTo(["technical", "project-number"]);
        await skillRegistry.Received(1).GetSkillInstructionsAsync(
            "technical-processor",
            Arg.Any<CancellationToken>());
        await llm.Received(1).GenerateAsync(
            Arg.Any<string>(),
            Arg.Is<string>(prompt => prompt.Contains("mapped skill type: Technical")
                && prompt.Contains("project_number")),
            0.2f,
            Arg.Any<CancellationToken>());
    }
}

public class ClassificationTests
{
    [Fact]
    public void ClassificationResult_BillType_MapsCorrectly()
    {
        var json = """{"type": "Bill", "confidence": 0.95, "reasoning": "Contains utility provider, account number, billing period"}""";
        var result = System.Text.Json.JsonSerializer.Deserialize<ClassificationResult>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        result.Should().NotBeNull();
        result!.Type.Should().Be("Bill");
        result.Confidence.Should().BeGreaterThanOrEqualTo(0.9);
    }

    [Fact]
    public void ClassificationResult_InvoiceType_MapsCorrectly()
    {
        var json = """{"type": "Invoice", "confidence": 0.88, "reasoning": "Contains vendor, line items, invoice number"}""";
        var result = System.Text.Json.JsonSerializer.Deserialize<ClassificationResult>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        result.Should().NotBeNull();
        result!.Type.Should().Be("Invoice");
    }

    [Fact]
    public void WellKnownDocumentTypes_ContainsBillAndInvoice()
    {
        WellKnownDocumentTypes.All.Should().Contain("Bill");
        WellKnownDocumentTypes.All.Should().Contain("Invoice");
    }

    [Fact]
    public void WellKnownDocumentTypes_BillAndInvoice_AreDifferentTypes()
    {
        // Confirm they are separate types (for skill routing)
        WellKnownDocumentTypes.All.Should().Contain("Bill");
        WellKnownDocumentTypes.All.Should().Contain("Invoice");
        WellKnownDocumentTypes.Bill.Should().NotBe(WellKnownDocumentTypes.Invoice);
    }

    [Fact]
    public void SkillRegistry_BillAndInvoice_MapToDifferentSkills()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skills_class_{Guid.NewGuid()}");
        Directory.CreateDirectory(tempDir);

        try
        {
            File.WriteAllText(Path.Combine(tempDir, "bill.md"), """
                ---
                name: bill-processor
                documentTypes:
                  - Bill
                ---
                Bill skill
                """);

            File.WriteAllText(Path.Combine(tempDir, "invoice.md"), """
                ---
                name: invoice-processor
                documentTypes:
                  - Invoice
                  - Receipt
                ---
                Invoice skill
                """);

            var options = Options.Create(new ProcessingOptions { SkillsDirectory = tempDir });
            var registry = new FileSkillRegistry(options, NullLogger<FileSkillRegistry>.Instance);

            // Bill maps to bill-processor
            registry.GetSkillNameForDocumentType("Bill").Should().Be("bill-processor");

            // Invoice maps to invoice-processor
            registry.GetSkillNameForDocumentType("Invoice").Should().Be("invoice-processor");

            // Receipt also maps to invoice-processor
            registry.GetSkillNameForDocumentType("Receipt").Should().Be("invoice-processor");
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}

public class EmbeddingOptimizationTests
{
    [Fact]
    public async Task Pipeline_EmbedsSummaryOnly_NotFullExtraction()
    {
        // This test verifies the multi-chunk embedding:
        // - Chunk 0 (overview): summary + metadata
        // - Chunks 1..N: content chunks from FullExtraction
        // The overview embedding should contain summary and type metadata.
        // Large documents should produce multiple embeddings.
        var detector = Substitute.For<IFileTypeDetector>();
        var llm = Substitute.For<ILlmService>();
        var embedding = Substitute.For<IEmbeddingService>();
        var vectorStore = Substitute.For<IVectorStore>();
        var skillRegistry = Substitute.For<ISkillRegistry>();
        var repository = Substitute.For<IProcessedFileRepository>();

        var tempFile = Path.Combine(Path.GetTempPath(), $"test_embed_{Guid.NewGuid()}.txt");
        // Create a large document that will be chunked (10000 chars > 2000 chunk size)
        await File.WriteAllTextAsync(tempFile, new string('x', 10000));

        try
        {
            detector.DetectAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns((FileCategory.Text, "text/plain"));

            var textExtractor = Substitute.For<IContentExtractor>();
            textExtractor.SupportedCategory.Returns(FileCategory.Text);
            textExtractor.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Result.Ok(new string('x', 10000)));

            llm.GenerateJsonAsync<ClassificationResult>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Result.Ok(new ClassificationResult { Type = "Report", Confidence = 0.9 }));

            llm.GenerateJsonAsync<StructuredResult>(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
                .Returns(Result.Ok(new StructuredResult { Summary = "Test summary", Tags = ["report"] }));

            embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Result.Ok(new float[] { 0.1f, 0.2f, 0.3f }));

            repository.AddAsync(Arg.Any<ProcessedFile>(), Arg.Any<CancellationToken>())
                .Returns(ci => ci.Arg<ProcessedFile>());

            var watcherOptions = Options.Create(new WatcherOptions { SourceFolder = Path.GetTempPath() });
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

            await pipeline.Handle(new FileSentinel.Application.Features.FileProcessing.Commands.ProcessFileCommand(tempFile), default);

            // Large doc (10000 chars) → overview + content chunks → multiple embedding calls
            await embedding.Received().GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
            var embeddingCalls = embedding.ReceivedCalls()
                .Count(c => c.GetMethodInfo().Name == "GenerateEmbeddingAsync");
            embeddingCalls.Should().BeGreaterThan(1, "large documents should produce multiple chunk embeddings");

            // Multiple vector store upserts (overview + chunks)
            await vectorStore.Received().UpsertAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(),
                Arg.Any<Dictionary<string, string>>(), Arg.Any<CancellationToken>());

            // Verify the overview embedding contains summary and type metadata
            await vectorStore.Received().UpsertAsync(
                Arg.Any<string>(),
                Arg.Is<string>(c => c.Contains("Test summary") && c.Contains("Report")),
                Arg.Any<float[]>(),
                Arg.Any<Dictionary<string, string>>(),
                Arg.Any<CancellationToken>());
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}

public class SkillContentTests
{
    [Fact]
    public void BillSkill_ContainsServiceTypeField()
    {
        var skillPath = FindSkillFile("bill-processor.md");
        if (skillPath == null) return; // Skip if skills not available

        var content = File.ReadAllText(skillPath);

        content.Should().Contain("service_type", "Bill skill must have service_type field for categorization");
        content.Should().Contain("provider_name");
        content.Should().Contain("total_amount");
        content.Should().Contain("billing_period");
    }

    [Fact]
    public void InvoiceSkill_DoesNotCoverBills()
    {
        var skillPath = FindSkillFile("invoice-processor.md");
        if (skillPath == null) return;

        var content = File.ReadAllText(skillPath);

        content.Should().Contain("NOT utility bills",
            "Invoice skill should clarify it's not for utility bills");
        content.Should().Contain("vendor_name");
        content.Should().Contain("invoice_number");
    }

    [Fact]
    public void BillSkill_HasOrganizationHints()
    {
        var skillPath = FindSkillFile("bill-processor.md");
        if (skillPath == null) return;

        var content = File.ReadAllText(skillPath);

        content.Should().Contain("organize_by",
            "Bill skill should have organization hints for file sorting");
    }

    private static string? FindSkillFile(string fileName)
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "FileSentinel.Console", "skills", fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "..", "..", "FileSentinel.Console", "skills", fileName),
        };

        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }
}


