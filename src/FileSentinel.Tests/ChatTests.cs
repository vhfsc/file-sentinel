using FluentAssertions;
using FluentResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Rag;

namespace FileSentinel.Tests;

public class RagQueryClassificationTests
{
    [Theory]
    [InlineData("how many PDF files do I have", QueryType.Metadata)]
    [InlineData("count all invoices", QueryType.Metadata)]
    [InlineData("list all documents", QueryType.Metadata)]
    [InlineData("show me recent files", QueryType.Metadata)]
    [InlineData("find receipt from amazon", QueryType.Metadata)]
    [InlineData("which files were processed today", QueryType.Metadata)]
    [InlineData("latest uploaded documents", QueryType.Metadata)]
    public void ClassifyQuery_Metadata_Queries(string query, QueryType expected)
    {
        var result = InvokeClassify(query);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("summarize the annual report", QueryType.Semantic)]
    [InlineData("explain the contents of my contract", QueryType.Semantic)]
    [InlineData("what does the invoice say about shipping", QueryType.Semantic)]
    [InlineData("tell me about the budget document", QueryType.Semantic)]
    [InlineData("describe the resume", QueryType.Semantic)]
    [InlineData("compare invoice A and invoice B", QueryType.Semantic)]
    [InlineData("content of the memo", QueryType.Semantic)]
    public void ClassifyQuery_Semantic_Queries(string query, QueryType expected)
    {
        var result = InvokeClassify(query);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("what is the total of all invoices", QueryType.Hybrid)]
    [InlineData("calculate the sum of expenses", QueryType.Hybrid)]
    [InlineData("how much did I spend on utilities", QueryType.Hybrid)]
    [InlineData("average cost per document", QueryType.Hybrid)]
    [InlineData("add up all the amounts", QueryType.Hybrid)]
    public void ClassifyQuery_Calculation_Queries(string query, QueryType expected)
    {
        var result = InvokeClassify(query);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("hello", QueryType.Hybrid)]
    [InlineData("what can you help me with", QueryType.Hybrid)]
    [InlineData("process this file", QueryType.Hybrid)]
    public void ClassifyQuery_Ambiguous_DefaultsToHybrid(string query, QueryType expected)
    {
        var result = InvokeClassify(query);
        result.Should().Be(expected);
    }

    private static QueryType InvokeClassify(string query)
    {
        // ClassifyQuery is private static — invoke via reflection
        var method = typeof(RagQueryHandler).GetMethod(
            "ClassifyQuery",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull("ClassifyQuery method should exist");
        return (QueryType)method!.Invoke(null, [query])!;
    }
}

public class RagQueryHandlerTests
{
    private readonly ILlmService _llm = Substitute.For<ILlmService>();
    private readonly IEmbeddingService _embedding = Substitute.For<IEmbeddingService>();
    private readonly IVectorStore _vectorStore = Substitute.For<IVectorStore>();
    private readonly IProcessedFileRepository _repository = Substitute.For<IProcessedFileRepository>();

    private RagQueryHandler CreateHandler(RagOptions? options = null) => new(
        _llm, _embedding, _vectorStore, _repository,
        new DataExtractionAgent(_llm, NullLogger<DataExtractionAgent>.Instance),
        Options.Create(options ?? new RagOptions()), NullLogger<RagQueryHandler>.Instance);

    [Fact]
    public async Task QueryAsync_ReturnsLlmResponse()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Here is your answer."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("hello");

        result.IsSuccess.Should().BeTrue();
        result.Value.Answer.Should().Be("Here is your answer.");
    }

    [Fact]
    public async Task QueryAsync_StripsThinkTags()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("<think>Let me reason about this...</think>The answer is 42."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("what is the answer");

        result.IsSuccess.Should().BeTrue();
        result.Value.Answer.Should().Be("The answer is 42.");
        result.Value.Answer.Should().NotContain("<think>");
    }

    [Fact]
    public async Task QueryAsync_MetadataQuery_SearchesRepository()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "invoice_001.pdf",
                OriginalFilePath = "/docs/invoice_001.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = WellKnownDocumentTypes.Invoice,
                Summary = "Electric bill for January",
                StructuredDataJson = "{\"amount\": 150.00}"
            }
        };
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("You have 1 invoice."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("how many invoices do I have");

        result.IsSuccess.Should().BeTrue();
        result.Value.SourceCount.Should().BeGreaterThan(0);
        await _repository.Received().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_SemanticQuery_SearchesVectorStore()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>
            {
                new("doc1", 0.85, "The annual report shows revenue growth of 15%.", new Dictionary<string, string>())
            });
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Revenue grew 15%."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("summarize the annual report");

        result.IsSuccess.Should().BeTrue();
        result.Value.QueryType.Should().Be("Semantic");
        result.Value.SourceCount.Should().BeGreaterThan(0);
        await _vectorStore.Received().SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_HybridQuery_SearchesBothSources()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "bill_jan.pdf",
                OriginalFilePath = "/docs/bill_jan.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = WellKnownDocumentTypes.Invoice,
                Summary = "Electric bill $150",
                StructuredDataJson = "{\"amount\": 150.00}"
            },
            new()
            {
                OriginalFileName = "bill_feb.pdf",
                OriginalFilePath = "/docs/bill_feb.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = WellKnownDocumentTypes.Invoice,
                Summary = "Electric bill $175",
                StructuredDataJson = "{\"amount\": 175.00}"
            }
        };
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Total is $325."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("what is the total of all bills");

        result.IsSuccess.Should().BeTrue();
        // Both repository and vector store should be searched for hybrid
        await _repository.Received().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _embedding.Received().GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_WithConversationHistory_IncludesHistoryInPrompt()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Follow-up answer.");
            });

        var history = new List<(string Role, string Text)>
        {
            ("user", "What invoices do I have?"),
            ("assistant", "You have 3 invoices."),
            ("user", "Tell me more about the first one")
        };

        var handler = CreateHandler();
        var result = await handler.QueryAsync("Tell me more about the first one", history);

        result.IsSuccess.Should().BeTrue();
        capturedSystemPrompt.Should().Contain("CONVERSATION HISTORY:");
        capturedSystemPrompt.Should().Contain("What invoices do I have?");
        capturedSystemPrompt.Should().Contain("You have 3 invoices.");
    }

    [Fact]
    public async Task QueryAsync_WithoutHistory_OmitsHistorySection()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Response.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("hello");

        capturedSystemPrompt.Should().NotContain("CONVERSATION HISTORY:");
    }

    [Fact]
    public async Task QueryAsync_LlmFails_ReturnsFailure()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Fail<string>("LLM connection failed"));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("hello");

        result.IsFailed.Should().BeTrue();
    }

    [Fact]
    public async Task QueryAsync_EmbeddingFails_StillReturnsFromSqlOnly()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "doc.pdf",
                OriginalFilePath = "/docs/doc.pdf",
                FileCategory = FileCategory.Pdf,
                Summary = "A test doc"
            }
        };
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Fail<float[]>("Embedding service failed"));
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Based on the doc..."));

        var handler = CreateHandler();
        // "how much" triggers Hybrid, so both SQL and vectors are attempted
        var result = await handler.QueryAsync("how much is in doc.pdf");

        result.IsSuccess.Should().BeTrue();
        result.Value.SourceCount.Should().Be(1); // SQL results only, vector failed gracefully
    }

    [Fact]
    public async Task QueryAsync_SystemPrompt_ContainsExpectedSections()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Ok.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("test query");

        capturedSystemPrompt.Should().Contain("File Sentinel");
        capturedSystemPrompt.Should().Contain("RULES:");
        capturedSystemPrompt.Should().Contain("DOCUMENT CONTEXT:");
    }

    [Fact]
    public async Task QueryAsync_WithDocumentContext_IncludesFileDetails()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "receipt_amazon.pdf",
                OriginalFilePath = "/docs/receipt_amazon.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = "receipt",
                Summary = "Amazon purchase receipt for $49.99",
                StructuredDataJson = "{\"vendor\": \"Amazon\", \"amount\": 49.99}"
            }
        };
        files[0].Tags.Add(new FileTag { Name = "shopping", Source = TagSource.Ai });

        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Found receipt.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("find receipt from amazon");

        capturedSystemPrompt.Should().Contain("receipt_amazon.pdf");
        capturedSystemPrompt.Should().Contain("shopping");
        capturedSystemPrompt.Should().Contain("Amazon purchase receipt");
        capturedSystemPrompt.Should().Contain("49.99");
    }

    [Fact]
    public async Task QueryAsync_FollowUpInheritsPreviousFileTarget()
    {
        var resumeFile = new ProcessedFile
        {
            OriginalFileName = "T. Informática.docx",
            OriginalFilePath = "/docs/T. Informática.docx",
            FileCategory = FileCategory.Docx,
            DocumentType = WellKnownDocumentTypes.Resume,
            Summary = "Resume for Ricardo Carvalho",
            StructuredDataJson = "{\"education\":[{\"degree\":\"Formação Modular Recepcionista de Hotel\"}]}",
            FullExtraction = "Centro de Emprego e Formação Profissional do Porto"
        };

        _repository.FindByFileNameAsync("T. Informática.docx", Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile> { resumeFile });
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("He also completed hotel receptionist training.");
            });

        var history = new List<(string Role, string Text)>
        {
            ("user", "@file:T. Informática.docx"),
            ("assistant", "Resume loaded."),
            ("user", "any more courses?")
        };

        var handler = CreateHandler();
        var result = await handler.QueryAsync("any more courses?", history);

        result.IsSuccess.Should().BeTrue();
        result.Value.SourceFiles.Should().Contain("T. Informática.docx");
        capturedSystemPrompt.Should().Contain("TARGETED SEARCH");
        capturedSystemPrompt.Should().Contain("CONVERSATION FOCUS");
        await _repository.Received().FindByFileNameAsync("T. Informática.docx", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_ReturnsDistinctSourceFiles()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>
            {
                new()
                {
                    OriginalFileName = "resume.docx",
                    OriginalFilePath = "/docs/resume.docx",
                    FileCategory = FileCategory.Docx,
                    DocumentType = WellKnownDocumentTypes.Resume,
                    Summary = "Resume"
                }
            });
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>
            {
                new("1", 0.89, "resume snippet", new Dictionary<string, string> { ["fileName"] = "resume.docx" }),
                new("2", 0.84, "invoice snippet", new Dictionary<string, string> { ["fileName"] = "invoice.pdf" })
            });
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Answer."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("tell me about resume");

        result.Value.SourceFiles.Should().BeEquivalentTo(["invoice.pdf", "resume.docx"]);
        result.Value.SourceCount.Should().Be(2);
    }

    [Fact]
    public async Task QueryAsync_SystemPrompt_IncludesCustomAddendum()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Answer.");
            });

        var handler = CreateHandler(new RagOptions
        {
            SystemPromptAddendum = "Always mention if education arrays contain short courses."
        });

        await handler.QueryAsync("what education does he have?");

        capturedSystemPrompt.Should().Contain("CUSTOM CHAT INSTRUCTIONS:");
        capturedSystemPrompt.Should().Contain("short courses");
    }

    [Fact]
    public async Task QueryAsync_MultipleThinkTags_AllStripped()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("<think>First thought</think>Part one. <think>Second thought</think>Part two."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("query");

        result.Value.Answer.Should().Be("Part one. Part two.");
    }

    [Fact]
    public async Task QueryAsync_SystemPrompt_ContainsLanguageRule()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Resposta.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("que faturas tenho?");

        capturedSystemPrompt.Should().Contain("SAME LANGUAGE");
    }

    [Fact]
    public async Task QueryAsync_SystemPrompt_ContainsSelfCheckRule()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Done.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("list all bills");

        capturedSystemPrompt.Should().Contain("SELF-CHECK");
    }

    [Fact]
    public async Task QueryAsync_IncludesStructuredDataJsonInContext()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "edp_bill.pdf",
                OriginalFilePath = "/docs/edp_bill.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = "Bill",
                Summary = "EDP electricity bill",
                StructuredDataJson = "{\"entity_name\": \"EDP\", \"total_amount\": \"42.50\", \"entity_nif_tax_id\": \"500697370\"}"
            }
        };
        files[0].Tags.Add(new FileTag { Name = "electricity", Source = TagSource.Ai });

        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("EDP bill found.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("show EDP bill");

        capturedSystemPrompt.Should().Contain("Structured Data (JSON");
        capturedSystemPrompt.Should().Contain("entity_name");
        capturedSystemPrompt.Should().Contain("500697370");
    }

    [Fact]
    public async Task QueryAsync_ConversationHistory_TruncatesLongResponses()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Follow up answer.");
            });

        var longResponse = new string('x', 1200);
        var history = new List<(string, string)>
        {
            ("user", "first question"),
            ("assistant", longResponse),
            ("user", "follow up")
        };

        var handler = CreateHandler();
        await handler.QueryAsync("follow up", history);

        // The long assistant response should be truncated in the history
        capturedSystemPrompt.Should().Contain("[...]");
        capturedSystemPrompt.Should().Contain("first question");
    }

    [Fact]
    public async Task QueryAsync_SystemPrompt_ContainsTimeContext()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Answer.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("what files were processed today");

        capturedSystemPrompt.Should().Contain("CURRENT DATE/TIME:");
    }

    [Fact]
    public async Task QueryAsync_WithFileTarget_IncludesTargetedSearchSection()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "edp_bill.pdf",
                OriginalFilePath = "/docs/edp_bill.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = "Bill",
                Summary = "EDP electricity bill",
                StructuredDataJson = "{\"total_amount\": \"42.50\"}"
            }
        };
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("The total is 42.50.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("@file:edp_bill.pdf what is the total?");

        capturedSystemPrompt.Should().Contain("TARGETED SEARCH");
        capturedSystemPrompt.Should().Contain("edp_bill.pdf");
    }

    [Fact]
    public async Task QueryAsync_WithTagTarget_IncludesTagInContext()
    {
        var files = new List<ProcessedFile>
        {
            new()
            {
                OriginalFileName = "water_bill.pdf",
                OriginalFilePath = "/docs/water_bill.pdf",
                FileCategory = FileCategory.Pdf,
                DocumentType = "Bill",
                Summary = "Water utility bill"
            }
        };
        _repository.GetByTagAsync("water", Arg.Any<CancellationToken>())
            .Returns(files);
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Found water bill.");
            });

        var handler = CreateHandler();
        await handler.QueryAsync("#water list all bills");

        capturedSystemPrompt.Should().Contain("TARGETED SEARCH");
        capturedSystemPrompt.Should().Contain("water");
        await _repository.Received().GetByTagAsync("water", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_WithExplicitFileTarget_SkipsVectorSearch()
    {
        var faqFile = new ProcessedFile
        {
            OriginalFileName = "ED_00FAQ_31.01.2022.pdf",
            OriginalFilePath = "/docs/ED_00FAQ_31.01.2022.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "Escola Digital FAQ about equipment and cooperation agreements",
            StructuredDataJson = "{\"questions\":[{\"group\":\"Acordo de Cooperação\",\"question\":\"Quem pode assinar?\",\"answer\":\"O representante legal do AE/EnA\"}]}",
            FullExtraction = "O Acordo de Cooperação tem de ser assinado pelo representante legal do AE/EnA."
        };

        _repository.FindByFileNameAsync("ED_00FAQ_31.01.2022.pdf", Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile> { faqFile });

        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("O representante legal do AE/EnA."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("@file:ED_00FAQ_31.01.2022.pdf quem pode assinar o acordo de cooperação?");

        result.IsSuccess.Should().BeTrue();

        // Vector search should NOT have been called — @file: targets use DB content only
        await _vectorStore.DidNotReceive().SimilaritySearchAsync(
            Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>());

        // Embedding should NOT have been generated either
        await _embedding.DidNotReceive().GenerateEmbeddingAsync(
            Arg.Any<string>(), Arg.Any<CancellationToken>());

        // Only the targeted file should appear in sources
        result.Value.SourceFiles.Should().ContainSingle().Which.Should().Be("ED_00FAQ_31.01.2022.pdf");

        // FindByFileNameAsync should have been called, NOT generic SearchAsync
        await _repository.Received().FindByFileNameAsync("ED_00FAQ_31.01.2022.pdf", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_WithExplicitFileTarget_OnlyLoadsTargetedFile_NotUnrelated()
    {
        // Simulates the exact bug: @file: targets a FAQ PDF but SearchAsync was returning
        // unrelated files (CV, invoices) because filename tokens matched across all fields.
        var faqFile = new ProcessedFile
        {
            OriginalFileName = "20260415-234341_ED_00FAQ_31.01.2022.pdf",
            OriginalFilePath = "/processed/faq/20260415-234341_ED_00FAQ_31.01.2022.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "FAQ sobre Escola Digital: acordos de cooperação, atribuição de equipamentos",
            StructuredDataJson = "{\"main_questions\":[\"Quem pode assinar o Acordo de Cooperação?\"]}",
            FullExtraction = "FAQ #3: Quem pode assinar o Acordo de Cooperação?\nO Acordo de Cooperação tem de ser assinado pelo representante legal do AE/EnA. A assinatura deve ser aposta na qualidade e com poderes para o ato."
        };

        // FindByFileNameAsync should return ONLY the exact match
        _repository.FindByFileNameAsync("20260415-234341_ED_00FAQ_31.01.2022.pdf", Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile> { faqFile });

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("O representante legal do AE/EnA.");
            });

        var handler = CreateHandler();
        var result = await handler.QueryAsync(
            "@file:20260415-234341_ED_00FAQ_31.01.2022.pdf quem pode assinar o acordo de cooperação?");

        result.IsSuccess.Should().BeTrue();
        result.Value.SourceFiles.Should().ContainSingle()
            .Which.Should().Be("20260415-234341_ED_00FAQ_31.01.2022.pdf");

        // System prompt should contain the FAQ content, NOT CV/invoice content
        capturedSystemPrompt.Should().Contain("representante legal");
        capturedSystemPrompt.Should().Contain("Acordo de Cooperação");
        capturedSystemPrompt.Should().NotContain("Ricardo Carvalho");  // CV data should NOT leak
        capturedSystemPrompt.Should().NotContain("Screenshot");        // Image data should NOT leak

        // Verify ONLY exact filename lookup was used, NOT fuzzy search
        await _repository.Received().FindByFileNameAsync(
            "20260415-234341_ED_00FAQ_31.01.2022.pdf", Arg.Any<CancellationToken>());
        await _repository.DidNotReceive().SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task QueryAsync_WithExplicitFileTarget_FallsBackToFilteredSearch()
    {
        // When FindByFileNameAsync returns nothing, fall back to SearchAsync
        // but filter results to only files that actually match the filename
        var faqFile = new ProcessedFile
        {
            OriginalFileName = "ED_00FAQ.pdf",
            OriginalFilePath = "/docs/ED_00FAQ.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "FAQ document"
        };
        var unrelatedFile = new ProcessedFile
        {
            OriginalFileName = "invoice_2024.pdf",
            OriginalFilePath = "/docs/invoice_2024.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "Invoice",
            Summary = "Random invoice"
        };

        // FindByFileNameAsync returns empty
        _repository.FindByFileNameAsync("ED_00FAQ.pdf", Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        // Fuzzy search returns both files (the old bug behavior)
        _repository.SearchAsync("ED_00FAQ.pdf", Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile> { faqFile, unrelatedFile });

        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok("Answer."));

        var handler = CreateHandler();
        var result = await handler.QueryAsync("@file:ED_00FAQ.pdf what is this?");

        result.IsSuccess.Should().BeTrue();
        // Only the FAQ file should appear — the invoice should be filtered out
        result.Value.SourceFiles.Should().ContainSingle().Which.Should().Be("ED_00FAQ.pdf");
    }

    [Fact]
    public async Task QueryAsync_TokenAwareTruncation_KeepsRecentTurnsLonger()
    {
        _repository.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<ProcessedFile>());
        _embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Ok(new float[384]));
        _vectorStore.SimilaritySearchAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(new List<VectorSearchResult>());

        string capturedSystemPrompt = "";
        _llm.GenerateAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedSystemPrompt = call.ArgAt<string>(0);
                return Result.Ok("Answer.");
            });

        // Create a medium-length response (500 chars) — should be truncated but with [...]
        var mediumResponse = new string('a', 500);
        var history = new List<(string, string)>
        {
            ("user", "first question"),
            ("assistant", mediumResponse),
            ("user", "second question"),
            ("assistant", "Short answer."),
            ("user", "follow up")
        };

        var handler = CreateHandler();
        await handler.QueryAsync("follow up", history);

        // Medium response should be kept mostly (it's recent) but truncated with [...]
        capturedSystemPrompt.Should().Contain("[...]");
        // Short answer should be kept fully
        capturedSystemPrompt.Should().Contain("Short answer.");
        // Oldest user question should still be present
        capturedSystemPrompt.Should().Contain("first question");
    }
}

public class QueryDirectiveParsingTests
{
    [Fact]
    public void ParseQueryDirectives_FileTarget_ExtractsFileName()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:invoice.pdf what is the total");
        files.Should().ContainSingle().Which.Should().Be("invoice.pdf");
        tags.Should().BeEmpty();
        clean.Should().Be("what is the total");
    }

    [Fact]
    public void ParseQueryDirectives_FileTarget_WithSpaces_ExtractsFullFileName()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:T. Informática.docx what education does he have?");
        files.Should().ContainSingle().Which.Should().Be("T. Informática.docx");
        tags.Should().BeEmpty();
        clean.Should().Be("what education does he have?");
    }

    [Fact]
    public void ParseQueryDirectives_TagTarget_ExtractsTag()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("#electricity list all bills");
        tags.Should().ContainSingle().Which.Should().Be("electricity");
        files.Should().BeEmpty();
        clean.Should().Be("list all bills");
    }

    [Fact]
    public void ParseQueryDirectives_MultipleTargets_ExtractsAll()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:bill.pdf #utility what is the total?");
        files.Should().ContainSingle().Which.Should().Be("bill.pdf");
        tags.Should().ContainSingle().Which.Should().Be("utility");
        clean.Should().Be("what is the total?");
    }

    [Fact]
    public void ParseQueryDirectives_NoDirectives_ReturnsOriginalQuery()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("how many invoices do I have");
        files.Should().BeEmpty();
        tags.Should().BeEmpty();
        clean.Should().Be("how many invoices do I have");
    }

    [Fact]
    public void ParseQueryDirectives_MultipleTags_ExtractsAll()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("#water #edp sum all amounts");
        tags.Should().HaveCount(2);
        tags.Should().Contain("water");
        tags.Should().Contain("edp");
        clean.Should().Be("sum all amounts");
    }

    [Fact]
    public void ParseQueryDirectives_OnlyDirectives_FallsBackToOriginal()
    {
        var (clean, files, tags) = RagQueryHandler.ParseQueryDirectives("@file:test.pdf");
        files.Should().ContainSingle();
        // When clean query is empty, falls back to original
        clean.Should().Be("@file:test.pdf");
    }
}

public class FaqContextFormattingTests
{
    /// <summary>
    /// Build a ProcessedFile with N Q&A pairs for testing.
    /// </summary>
    private static ProcessedFile CreateFaqFile(int pairCount)
    {
        var pairs = Enumerable.Range(1, pairCount).Select(i => new
        {
            q = $"Pergunta número {i}?",
            a = $"Resposta à pergunta {i}.",
            page = (i - 1) / 5 + 1
        }).ToList();

        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            document_title = "FAQ - Test",
            total_questions = pairCount,
            qa_pairs = pairs
        });

        return new ProcessedFile
        {
            OriginalFileName = "FAQ_Test.pdf",
            OriginalFilePath = "/test/FAQ_Test.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = $"FAQ document with {pairCount} questions.",
            StructuredDataJson = json,
            FullExtraction = "Some raw text content...",
        };
    }

    [Fact]
    public void FormatFileContext_SmallFaqFile_IncludesAllPairs()
    {
        var file = CreateFaqFile(10);
        var context = InvokeFormatFileContext(file, userQuery: "test");
        context.Should().Contain("Q1 (");
        context.Should().Contain("Q10 (");
        context.Should().Contain("Pergunta número 1?");
        context.Should().Contain("Pergunta número 10?");
    }

    [Fact]
    public void FormatFileContext_LargeFaqFile_FiltersToRelevantPairs()
    {
        var file = CreateFaqFile(53);
        var context = InvokeFormatFileContext(file, userQuery: "pergunta 22");

        // Q22 MUST be present (exact number match)
        context.Should().Contain("Q22 (");
        context.Should().Contain("Pergunta número 22?");
        context.Should().Contain("Resposta à pergunta 22.");

        // Should show filtering note
        context.Should().Contain("most relevant");

        // Should NOT contain all 53 pairs
        context.Should().NotContain("Q53 (");
    }

    [Fact]
    public void FormatFileContext_LargeFaqFile_NoQuery_IncludesAllPairs()
    {
        var file = CreateFaqFile(53);
        var context = InvokeFormatFileContext(file, userQuery: null);

        // Without a query, all pairs are included (caller's responsibility to set query)
        context.Should().Contain("Q1 (");
        context.Should().Contain("Q53 (");
    }

    [Fact]
    public void FormatFileContext_LargeFaqFile_WordOverlapFindsMatch()
    {
        // Build a FAQ with specific distinguishable questions
        var pairs = new List<object>
        {
            new { q = "Como fazer a entrega dos equipamentos?", a = "A entrega deve ser feita presencialmente.", page = 1 },
            new { q = "Onde consultar documentação?", a = "Na página de Apoio TIC.", page = 1 },
            new { q = "Posso entregar os computadores sem o kit de conetividade?", a = "Não. Os computadores devem incluir hotspot e cartão SIM.", page = 3 },
        };
        // Pad to >15 pairs
        for (int i = 4; i <= 30; i++)
            pairs.Add(new { q = $"Filler question {i} about administration procedures?", a = $"Filler answer {i}.", page = i / 5 + 1 });

        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            document_title = "FAQ - Test",
            total_questions = pairs.Count,
            qa_pairs = pairs
        });
        var file = new ProcessedFile
        {
            OriginalFileName = "FAQ_Test.pdf",
            OriginalFilePath = "/test/FAQ_Test.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "FAQ with equipment delivery questions.",
            StructuredDataJson = json,
            FullExtraction = "Some text...",
        };

        var context = InvokeFormatFileContext(file, userQuery: "computadores sem kit de conetividade");

        // The matching question MUST be in context
        context.Should().Contain("Posso entregar os computadores sem o kit de conetividade?");
        context.Should().Contain("hotspot e cartão SIM");
    }

    [Fact]
    public void ScoreAndSelectQAPairs_FindsByQuestionNumber()
    {
        var allPairs = Enumerable.Range(1, 53)
            .Select(i => (i, $"Question {i} text?", $"Answer {i}.", (i - 1) / 5 + 1))
            .ToList();

        var result = RagQueryHandler.ScoreAndSelectQAPairs(allPairs, "pergunta 22", 15);

        result.Should().Contain(p => p.Index == 22);
        result.First(p => p.Index == 22).Q.Should().Be("Question 22 text?");
    }

    [Fact]
    public void ScoreAndSelectQAPairs_FindsBySubstringMatch()
    {
        var allPairs = new List<(int Index, string Q, string A, int Page)>
        {
            (1, "How to setup?", "Follow the guide.", 1),
            (2, "Where to download?", "From the website.", 1),
            (3, "Can I deliver computers without connectivity kit?", "No, you must include hotspot and SIM card.", 3),
            (4, "What are the deadlines?", "End of month.", 2),
            (5, "How to sign digitally?", "Use Cartão de Cidadão.", 2),
        };
        // Pad to >15
        for (int i = 6; i <= 25; i++)
            allPairs.Add((i, $"Filler Q{i}?", $"Filler A{i}.", i / 5));

        var result = RagQueryHandler.ScoreAndSelectQAPairs(allPairs, "computers without connectivity kit", 5);

        result.Should().Contain(p => p.Index == 3);
    }

    [Fact]
    public void ScoreAndSelectQAPairs_IncludesNeighbors()
    {
        var allPairs = Enumerable.Range(1, 30)
            .Select(i => (i, $"Question {i}?", $"Answer {i}.", 1))
            .ToList();

        var result = RagQueryHandler.ScoreAndSelectQAPairs(allPairs, "Question 15", 5);

        // Should include Q15 and its neighbors Q14, Q16
        result.Should().Contain(p => p.Index == 15);
        result.Should().Contain(p => p.Index == 14, "neighbor Q14 should be included");
        result.Should().Contain(p => p.Index == 16, "neighbor Q16 should be included");
    }

    private static string InvokeFormatFileContext(ProcessedFile file, string? userQuery)
    {
        var method = typeof(RagQueryHandler).GetMethod(
            "FormatFileContext",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull("FormatFileContext method should exist");
        return (string)method!.Invoke(null, [file, false, QueryIntent.FactualLookup, userQuery, false])!;
    }

    private static string InvokeFormatFileContext(ProcessedFile file, string? userQuery,
        bool includeFullExtraction, QueryIntent intent, bool compactMode)
    {
        var method = typeof(RagQueryHandler).GetMethod(
            "FormatFileContext",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull("FormatFileContext method should exist");
        return (string)method!.Invoke(null, [file, includeFullExtraction, intent, userQuery, compactMode])!;
    }
}

public class BillContextFormattingTests
{
    private static ProcessedFile CreateBillFile(string name, string docType, int fullExtractionLength = 15000)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            document_title = name,
            total_amount = "79.53€",
            entity = "EDP Comercial",
            summary = "Electricity bill for May-June 2023",
            line_items = new[]
            {
                new { description = "Electricity", amount = "48.25€" },
                new { description = "Gas", amount = "16.95€" },
                new { description = "Taxes", amount = "14.33€" }
            }
        });

        return new ProcessedFile
        {
            OriginalFileName = name,
            OriginalFilePath = $"/test/{name}",
            FileCategory = FileCategory.Pdf,
            DocumentType = docType,
            Summary = $"Utility bill from EDP for 79.53€",
            StructuredDataJson = json,
            FullExtraction = new string('X', fullExtractionLength),
        };
    }

    [Fact]
    public void FormatFileContext_Bill_CompactMode_ExcludesFullExtraction()
    {
        var file = CreateBillFile("EDP.pdf", "Bill");
        var context = InvokeCompact(file, "what is the total?", true);

        context.Should().Contain("79.53");
        context.Should().Contain("EDP Comercial");
        context.Should().NotContain("XXXX", "compact mode should not include raw text");
    }

    [Fact]
    public void FormatFileContext_Bill_NormalMode_CapsRawText()
    {
        var file = CreateBillFile("EDP.pdf", "Bill", fullExtractionLength: 15000);
        var context = InvokeCompact(file, "what is the total?", false);

        context.Should().Contain("79.53");
        // Bill with good JSON caps raw text to 2000 chars, so 15000 char extraction should be truncated
        context.Should().Contain("[... truncated]");
    }

    [Fact]
    public void FormatFileContext_Invoice_CompactMode_ExcludesFullExtraction()
    {
        var file = CreateBillFile("Invoice001.pdf", "Invoice");
        var context = InvokeCompact(file, "total amount?", true);

        context.Should().Contain("79.53");
        context.Should().NotContain("XXXX");
    }

    [Fact]
    public void FormatFileContext_Bill_NormalMode_IncludesStructuredData()
    {
        var file = CreateBillFile("Water.pdf", "Bill", fullExtractionLength: 500);
        var context = InvokeCompact(file, "total?", false);

        context.Should().Contain("STRUCTURED DATA");
        context.Should().Contain("79.53");
        context.Should().Contain("Electricity");
    }

    private static string InvokeCompact(ProcessedFile file, string? userQuery, bool compactMode)
    {
        var method = typeof(RagQueryHandler).GetMethod(
            "FormatFileContext",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        method.Should().NotBeNull("FormatFileContext method should exist");
        return (string)method!.Invoke(null, [file, true, QueryIntent.FactualLookup, userQuery, compactMode])!;
    }
}

public class StripTimestampPrefixesTests
{
    [Theory]
    [InlineData("20260417-220202_ED_00FAQ.pdf", "ED_00FAQ.pdf")]
    [InlineData("20260417-220202_20260416-002339_ED_00FAQ.pdf", "ED_00FAQ.pdf")]
    [InlineData("20260417-231533_20260417-223748_20260417-220202_20260417-002247_20260416-222340_20260416-002339_20260415-235648_20260415-234341_ED_00FAQ_31.01.2022.pdf",
        "ED_00FAQ_31.01.2022.pdf")]
    [InlineData("invoice_2023.pdf", "invoice_2023.pdf")]
    [InlineData("", "")]
    public void StripTimestampPrefixes_RemovesRepeatedTimestamps(string input, string expected)
    {
        var result = FileProcessingPipeline.StripTimestampPrefixes(input);
        result.Should().Be(expected);
    }
}

public class DirectQALookupTests
{
    private static string BuildFaqJson(int count = 53)
    {
        var pairs = Enumerable.Range(1, count).Select(i => new
        {
            q = $"Pergunta número {i} sobre o equipamento escolar?",
            a = $"Resposta detalhada para a pergunta {i}.",
            page = (i - 1) / 5 + 1
        }).ToList();

        return System.Text.Json.JsonSerializer.Serialize(new
        {
            document_title = "FAQ - Test",
            total_questions = count,
            qa_pairs = pairs
        });
    }

    [Theory]
    [InlineData("pergunta 22")]
    [InlineData("question 22")]
    [InlineData("Q22")]
    [InlineData("qual é a pergunta 22?")]
    [InlineData("número 22")]
    public void TryDirectQALookup_FindsByNumber(string query)
    {
        var json = BuildFaqJson();
        var result = RagQueryHandler.TryDirectQALookup(json, query);

        result.Should().NotBeNull();
        result.Should().Contain("Q22");
        result.Should().Contain("Pergunta número 22");
        result.Should().Contain("Resposta detalhada para a pergunta 22");
    }

    [Fact]
    public void TryDirectQALookup_FindsQ1()
    {
        var json = BuildFaqJson();
        var result = RagQueryHandler.TryDirectQALookup(json, "pergunta 1");

        result.Should().NotBeNull();
        result.Should().Contain("Q1");
        result.Should().Contain("Pergunta número 1");
    }

    [Fact]
    public void TryDirectQALookup_FindsQ53()
    {
        var json = BuildFaqJson();
        var result = RagQueryHandler.TryDirectQALookup(json, "pergunta 53");

        result.Should().NotBeNull();
        result.Should().Contain("Q53");
        result.Should().Contain("Pergunta número 53");
    }

    [Fact]
    public void TryDirectQALookup_CountQuery_UsesTotalQuestions()
    {
        var json = BuildFaqJson();
        var result = RagQueryHandler.TryDirectQALookup(json, "how many questions are there in this pdf?");

        result.Should().Be("The document contains 53 question-answer pairs.");
    }

    [Fact]
    public void TryDirectQALookup_CountQuery_FallsBackToPairCount()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            qa_pairs = new[]
            {
                new { q = "Pergunta 1?", a = "Resposta 1.", page = 1 },
                new { q = "Pergunta 2?", a = "Resposta 2.", page = 1 },
                new { q = "Pergunta 3?", a = "Resposta 3.", page = 1 }
            }
        });

        var result = RagQueryHandler.TryDirectQALookup(json, "quantas perguntas existem?");

        result.Should().Be("O documento contém 3 perguntas.");
    }

    [Fact]
    public void TryDirectQALookup_OutOfRange_ReturnsNull()
    {
        var json = BuildFaqJson();
        var result = RagQueryHandler.TryDirectQALookup(json, "pergunta 54");
        result.Should().BeNull();
    }

    [Fact]
    public void TryDirectQALookup_NoNumber_ShortQuery_ReturnsNull()
    {
        var json = BuildFaqJson();
        // Short queries without numbers should not match (avoid false positives)
        var result = RagQueryHandler.TryDirectQALookup(json, "equipamento");
        result.Should().BeNull();
    }

    [Fact]
    public void TryDirectQALookup_TextMatch_FindsByContent()
    {
        var pairs = new object[]
        {
            new { q = "Posso entregar os computadores sem o kit de conetividade?", a = "Não. Os computadores devem incluir hotspot.", page = 3 },
            new { q = "Filler question about other things?", a = "Filler answer.", page = 1 }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(new { qa_pairs = pairs });

        var result = RagQueryHandler.TryDirectQALookup(json, "posso entregar os computadores sem o kit de conetividade?");

        result.Should().NotBeNull();
        result.Should().Contain("hotspot");
    }

    [Fact]
    public void TryDirectQALookup_EmptyJson_ReturnsNull()
    {
        RagQueryHandler.TryDirectQALookup("{}", "pergunta 1").Should().BeNull();
        RagQueryHandler.TryDirectQALookup(null, "pergunta 1").Should().BeNull();
        RagQueryHandler.TryDirectQALookup("", "pergunta 1").Should().BeNull();
    }

    [Fact]
    public void TryDirectQALookup_NonFaqJson_ReturnsNull()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { total_amount = "150.00", vendor = "EDP" });
        RagQueryHandler.TryDirectQALookup(json, "pergunta 1").Should().BeNull();
    }
}

public class FaqChunkingTests
{
    [Fact]
    public void CreateFaqChunks_IncludesQNumberInContent()
    {
        var pairs = Enumerable.Range(1, 5).Select(i => new
        {
            q = $"Question {i}?",
            a = $"Answer {i}.",
            page = 1
        }).ToList();

        var json = System.Text.Json.JsonSerializer.Serialize(new { qa_pairs = pairs });
        var file = new ProcessedFile
        {
            OriginalFileName = "FAQ_Test.pdf",
            OriginalFilePath = "/test/FAQ_Test.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "Test FAQ",
            StructuredDataJson = json,
            FullExtraction = "text",
        };

        var chunks = DocumentChunkers.CreateChunks(file);

        // Q&A pair chunks should include the Q number
        var qaPairChunks = chunks.Where(c => c.ChunkType == ChunkType.QAPair).ToList();
        qaPairChunks.Should().HaveCount(5);

        var q3Chunk = qaPairChunks[2]; // 0-indexed, third pair
        q3Chunk.Content.Should().Contain("Q3/Pergunta 3");
        q3Chunk.Content.Should().Contain("A3:");
        q3Chunk.Content.Should().Contain("Question 3?");
    }

    [Fact]
    public void CreateFaqChunks_OverviewDoesNotIncludeAllQAPairs()
    {
        var pairs = Enumerable.Range(1, 53).Select(i => new
        {
            q = $"Pergunta número {i}?",
            a = $"Resposta longa para a pergunta {i}. Detalhes adicionais aqui.",
            page = (i - 1) / 5 + 1
        }).ToList();

        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            document_title = "FAQ - Test",
            total_questions = 53,
            qa_pairs = pairs
        });
        var file = new ProcessedFile
        {
            OriginalFileName = "FAQ_Test.pdf",
            OriginalFilePath = "/test/FAQ_Test.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "FAQ with 53 questions",
            StructuredDataJson = json,
            FullExtraction = "Some text",
        };

        var chunks = DocumentChunkers.CreateChunks(file);
        var overview = chunks.First(c => c.ChunkType == ChunkType.Overview);

        // Overview should NOT have all 53 Q&A pairs — only metadata
        overview.Content.Should().Contain("Total Q&A pairs: 53");
        overview.Content.Should().NotContain("Pergunta número 53?");
        overview.Content.Length.Should().BeLessThan(2000, "FAQ overview should be compact for embedding");
    }

    [Fact]
    public void CreateFaqChunks_MetadataIncludesQuestionNumber()
    {
        var pairs = new object[]
        {
            new { q = "First question?", a = "First answer.", page = 1 },
            new { q = "Second question?", a = "Second answer.", page = 1 }
        };
        var json = System.Text.Json.JsonSerializer.Serialize(new { qa_pairs = pairs });
        var file = new ProcessedFile
        {
            OriginalFileName = "FAQ.pdf",
            OriginalFilePath = "/test/FAQ.pdf",
            FileCategory = FileCategory.Pdf,
            DocumentType = "FAQ",
            Summary = "Test",
            StructuredDataJson = json,
            FullExtraction = "text",
        };

        var chunks = DocumentChunkers.CreateChunks(file);
        var qaPairs = chunks.Where(c => c.ChunkType == ChunkType.QAPair).ToList();

        // Metadata should include questionNumber
        qaPairs[0].MetadataJson.Should().Contain("\"questionNumber\":1");
        qaPairs[1].MetadataJson.Should().Contain("\"questionNumber\":2");
    }
}

public class OverviewChunkTruncationTests
{
    [Fact]
    public void CreateOverviewChunk_LargeStructuredData_IsTruncated()
    {
        // Create a file with massive structured data
        var items = Enumerable.Range(1, 500).Select(i => new
        {
            name = $"Item {i} with a fairly long description that takes up space",
            value = i * 100
        }).ToList();
        var json = System.Text.Json.JsonSerializer.Serialize(new { items });
        var file = new ProcessedFile
        {
            OriginalFileName = "huge.json",
            OriginalFilePath = "/test/huge.json",
            FileCategory = FileCategory.Text,
            DocumentType = "Report",
            Summary = "Report with many items",
            StructuredDataJson = json,
            FullExtraction = "text",
        };

        var chunks = DocumentChunkers.CreateChunks(file);
        var overview = chunks.First(c => c.ChunkType == ChunkType.Overview);

        // Should be truncated to stay within embedding limits
        overview.Content.Length.Should().BeLessThan(7000, "overview should be truncated for embedding model");
    }
}
