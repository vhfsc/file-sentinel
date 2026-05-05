using System.Text.Json;
using FluentAssertions;
using FluentResults;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Application.Features.FileProcessing.Saga;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Rag;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Wolverine.Attributes;

namespace FileSentinel.Tests;

public class FileProcessingSagaTests
{
    [Fact]
    public async Task persisted_saga_steps_process_file_to_completion()
    {
        await using var harness = await SagaHarness.StartAsync();
        var filePath = await harness.CreateFileAsync(
            "resume.txt",
            "John Doe\nSoftware Engineer\nExperience: 5 years building distributed systems");

        var sagaId = await harness.ProcessFileAsync(filePath);

        var stored = await harness.Db.ProcessedFiles
            .Include(x => x.Tags)
            .SingleAsync();

        stored.OriginalFilePath.Should().Be(filePath);
        stored.StoredFilePath.Should().Be(filePath);
        stored.DocumentType.Should().Be(WellKnownDocumentTypes.Resume);
        stored.StructuredDataJson.Should().Contain("John Doe");
        stored.Tags.Select(x => x.Name).Should().Contain(new[] { "resume", "engineering" });

        var sagaState = await harness.LoadSagaAsync(sagaId);
        sagaState.Status.Should().Be(ProcessingStatus.Completed);
        sagaState.ProcessedFileId.Should().Be(stored.Id);
        sagaState.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task duplicate_detection_marks_failed_saga_without_failed_folder_move()
    {
        await using var harness = await SagaHarness.StartAsync();
        const string resumeContent = "John Doe\nSoftware Engineer\nExperience: 5 years building distributed systems";

        await harness.ProcessFileAsync(await harness.CreateFileAsync("resume-a.txt", resumeContent));
        var duplicatePath = await harness.CreateFileAsync("resume-b.txt", resumeContent);

        var (sagaId, failureEvent) = await harness.DetectDuplicateAsync(duplicatePath);

        failureEvent.Error.Should().StartWith("Duplicate file:");
        failureEvent.Step.Should().Be("Detection");
        failureEvent.MoveToFailedFolder.Should().BeFalse();

        var sagaState = await harness.LoadSagaAsync(sagaId);
        sagaState.Status.Should().Be(ProcessingStatus.Failed);
        sagaState.FailedStep.Should().Be("Detection");
        sagaState.ErrorMessage.Should().StartWith("Duplicate file:");

        File.Exists(duplicatePath).Should().BeTrue();
        Directory.Exists(harness.FailedFolderPath).Should().BeFalse();

        var storedFiles = await harness.Db.ProcessedFiles.ToListAsync();
        storedFiles.Should().HaveCount(1);
    }

    [Fact]
    public async Task structured_extraction_cancellation_marks_failed_saga()
    {
        await using var harness = await SagaHarness.StartAsync(
            structuredResultFactory: ct => throw new OperationCanceledException("cancelled", innerException: null, ct));
        var filePath = await harness.CreateFileAsync(
            "resume-timeout.txt",
            "John Doe\nSoftware Engineer\nExperience: 5 years building distributed systems");

        var (sagaId, failureEvent) = await harness.FailStructuredExtractionAsync(filePath);

        failureEvent.Step.Should().Be("StructuredExtraction");
        failureEvent.Error.Should().Contain("timed out or was cancelled");
        failureEvent.MoveToFailedFolder.Should().BeFalse();

        var sagaState = await harness.LoadSagaAsync(sagaId);
        sagaState.Status.Should().Be(ProcessingStatus.Failed);
        sagaState.FailedStep.Should().Be("StructuredExtraction");
        sagaState.ErrorMessage.Should().Contain("timed out or was cancelled");
    }

    [Fact]
    public void structured_extraction_handler_has_extended_timeout()
    {
        var method = typeof(ExtractStructuredDataHandler).GetMethod(nameof(ExtractStructuredDataHandler.Handle));

        var attribute = method?.GetCustomAttributes(typeof(MessageTimeoutAttribute), inherit: false)
            .OfType<MessageTimeoutAttribute>()
            .SingleOrDefault();

        attribute.Should().NotBeNull();
        attribute!.TimeoutInSeconds.Should().Be(900);
    }

    private sealed class SagaHarness : IAsyncDisposable
    {
        private readonly DetectFileTypeHandler _detectHandler;
        private readonly ExtractFileContentHandler _extractHandler;
        private readonly ClassifyDocumentHandler _classifyHandler;
        private readonly ExtractStructuredDataHandler _extractStructuredHandler;
        private readonly StoreProcessedFileHandler _storeHandler;

        private SagaHarness(
            string rootPath,
            ApplicationDbContext db,
            DetectFileTypeHandler detectHandler,
            ExtractFileContentHandler extractHandler,
            ClassifyDocumentHandler classifyHandler,
            ExtractStructuredDataHandler extractStructuredHandler,
            StoreProcessedFileHandler storeHandler)
        {
            RootPath = rootPath;
            Db = db;
            _detectHandler = detectHandler;
            _extractHandler = extractHandler;
            _classifyHandler = classifyHandler;
            _extractStructuredHandler = extractStructuredHandler;
            _storeHandler = storeHandler;
        }

        public string RootPath { get; }
        public string FailedFolderPath => Path.Combine(RootPath, "_failed");
        public ApplicationDbContext Db { get; }

        public static async Task<SagaHarness> StartAsync(
            Func<CancellationToken, Task<Result<StructuredResult>>>? structuredResultFactory = null)
        {
            var rootPath = Path.Combine(Path.GetTempPath(), "filesentinel-saga-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(rootPath);

            var skillsPath = Path.Combine(rootPath, "skills");
            Directory.CreateDirectory(skillsPath);

            var databasePath = Path.Combine(rootPath, "filesentinel.db");
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite($"Data Source={databasePath}")
                .Options;

            var db = new ApplicationDbContext(dbOptions);
            await db.Database.MigrateAsync();

            var detector = Substitute.For<IFileTypeDetector>();
            detector.DetectAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((FileCategory.Text, "text/plain")));

            var extractor = Substitute.For<IContentExtractor>();
            extractor.SupportedCategory.Returns(FileCategory.Text);
            extractor.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    var filePath = callInfo.ArgAt<string>(0);
                    return Task.FromResult(Result.Ok(File.ReadAllText(filePath)));
                });

            var llm = Substitute.For<ILlmService>();
            llm.GenerateJsonAsync<ClassificationResult>(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<float>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new ClassificationResult
                {
                    Type = WellKnownDocumentTypes.Resume,
                    Confidence = 0.95,
                    Reasoning = "Contains work experience and engineering skills"
                })));

            llm.GenerateJsonAsync<StructuredResult>(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<float>(),
                    Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    var ct = callInfo.ArgAt<CancellationToken>(3);
                    if (structuredResultFactory is not null)
                        return structuredResultFactory(ct);

                    return Task.FromResult(Result.Ok(new StructuredResult
                    {
                        Summary = "Resume for John Doe with software engineering experience.",
                        Tags = ["resume", "engineering"],
                        Json = JsonSerializer.SerializeToElement(new
                        {
                            name = "John Doe",
                            title = "Software Engineer",
                            experience_years = 5,
                            skills = new[] { "C#", "Distributed Systems" }
                        })
                    }));
                });

            var embedding = Substitute.For<IEmbeddingService>();
            embedding.GenerateEmbeddingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult(Result.Ok(new[] { 0.1f, 0.2f, 0.3f })));

            var vectorStore = Substitute.For<IVectorStore>();
            vectorStore.UpsertAsync(
                    Arg.Any<string>(),
                    Arg.Any<string>(),
                    Arg.Any<float[]>(),
                    Arg.Any<Dictionary<string, string>>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.CompletedTask);
            vectorStore.DeleteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.CompletedTask);
            vectorStore.DeleteByFileIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.CompletedTask);
            vectorStore.SimilaritySearchAsync(
                    Arg.Any<float[]>(),
                    Arg.Any<int>(),
                    Arg.Any<double>(),
                    Arg.Any<CancellationToken>())
                .Returns(Task.FromResult((IReadOnlyList<VectorSearchResult>)Array.Empty<VectorSearchResult>()));

            var skillRegistry = Substitute.For<ISkillRegistry>();
            skillRegistry.GetLoadedSkillNames().Returns(Array.Empty<string>());
            skillRegistry.GetSkillNameForDocumentType(WellKnownDocumentTypes.Resume).Returns("resume-skill");
            skillRegistry.GetSkillInstructionsAsync("resume-skill", Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<string?>("Extract resume identity, title, experience, and skill fields."));

            var repository = new ProcessedFileRepository(db);
            var pipeline = new FileProcessingPipeline(
                detector,
                new[] { extractor },
                llm,
                embedding,
                vectorStore,
                skillRegistry,
                repository,
                new SmartChunkingService(llm, NullLogger<SmartChunkingService>.Instance),
                new VisionQAExtractor(llm, NullLogger<VisionQAExtractor>.Instance),
                Options.Create(new WatcherOptions
                {
                    SourceFolder = rootPath,
                    ProcessedFolder = "_processed",
                    FailedFolder = "_failed",
                    KeepFilesInPlace = true
                }),
                new WatcherRuntimeState(),
                Options.Create(new ProcessingOptions
                {
                    SkillsDirectory = skillsPath,
                    EnableVisionQAExtraction = false
                }),
                new PipelineMetrics(),
                NullLogger<FileProcessingPipeline>.Instance,
                new FileProcessingNotifications());

            return new SagaHarness(
                rootPath,
                db,
                new DetectFileTypeHandler(db, pipeline),
                new ExtractFileContentHandler(db, pipeline),
                new ClassifyDocumentHandler(db, pipeline),
                new ExtractStructuredDataHandler(db, pipeline),
                new StoreProcessedFileHandler(db, pipeline));
        }

        public async Task<string> CreateFileAsync(string fileName, string content)
        {
            var filePath = Path.Combine(RootPath, fileName);
            await File.WriteAllTextAsync(filePath, content);
            return filePath;
        }

        public async Task<Guid> ProcessFileAsync(string filePath)
        {
            var detectedEvent = new FileDetectedEvent(filePath, Path.GetFileName(filePath), DateTime.UtcNow);
            var (saga, detectCommand) = FileProcessingSaga.Start(detectedEvent, NullLogger<FileProcessingSaga>.Instance);

            Db.SagaStates.Add(saga);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var typeResult = await _detectHandler.Handle(detectCommand, CancellationToken.None);
            var typeEvent = typeResult.Should().BeOfType<FileTypeIdentifiedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var persistedSaga = await LoadSagaAsync(saga.Id);
            var extractCommand = persistedSaga.Handle(typeEvent, NullLogger<FileProcessingSaga>.Instance);
            var extractResult = await _extractHandler.Handle(extractCommand, CancellationToken.None);
            var extractionEvent = extractResult.Should().BeOfType<ExtractionCompletedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            var classifyCommand = persistedSaga.Handle(extractionEvent, NullLogger<FileProcessingSaga>.Instance);
            var classificationEvent = await _classifyHandler.Handle(classifyCommand, CancellationToken.None);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            var structuredCommand = persistedSaga.Handle(classificationEvent, NullLogger<FileProcessingSaga>.Instance);
            var structuredResult = await _extractStructuredHandler.Handle(structuredCommand, CancellationToken.None);
            var structuredEvent = structuredResult.Should().BeOfType<StructuredDataExtractedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            var storeCommand = persistedSaga.Handle(structuredEvent, NullLogger<FileProcessingSaga>.Instance);
            var storeResult = await _storeHandler.Handle(storeCommand, CancellationToken.None);
            var storedEvent = storeResult.Should().BeOfType<FileStoredEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            persistedSaga.Handle(storedEvent, NullLogger<FileProcessingSaga>.Instance);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            return saga.Id;
        }

        public async Task<(Guid SagaId, FileProcessingFailedEvent FailureEvent)> DetectDuplicateAsync(string filePath)
        {
            var detectedEvent = new FileDetectedEvent(filePath, Path.GetFileName(filePath), DateTime.UtcNow);
            var (saga, detectCommand) = FileProcessingSaga.Start(detectedEvent, NullLogger<FileProcessingSaga>.Instance);

            Db.SagaStates.Add(saga);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var detectionResult = await _detectHandler.Handle(detectCommand, CancellationToken.None);
            var failureEvent = detectionResult.Should().BeOfType<FileProcessingFailedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var persistedSaga = await LoadSagaAsync(saga.Id);
            var moveCommand = persistedSaga.Handle(failureEvent, NullLogger<FileProcessingSaga>.Instance);
            moveCommand.Should().BeNull();
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            return (saga.Id, failureEvent);
        }

        public async Task<(Guid SagaId, FileProcessingFailedEvent FailureEvent)> FailStructuredExtractionAsync(string filePath)
        {
            var detectedEvent = new FileDetectedEvent(filePath, Path.GetFileName(filePath), DateTime.UtcNow);
            var (saga, detectCommand) = FileProcessingSaga.Start(detectedEvent, NullLogger<FileProcessingSaga>.Instance);

            Db.SagaStates.Add(saga);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var typeResult = await _detectHandler.Handle(detectCommand, CancellationToken.None);
            var typeEvent = typeResult.Should().BeOfType<FileTypeIdentifiedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            var persistedSaga = await LoadSagaAsync(saga.Id);
            var extractCommand = persistedSaga.Handle(typeEvent, NullLogger<FileProcessingSaga>.Instance);
            var extractResult = await _extractHandler.Handle(extractCommand, CancellationToken.None);
            var extractionEvent = extractResult.Should().BeOfType<ExtractionCompletedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            var classifyCommand = persistedSaga.Handle(extractionEvent, NullLogger<FileProcessingSaga>.Instance);
            var classificationEvent = await _classifyHandler.Handle(classifyCommand, CancellationToken.None);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            var structuredCommand = persistedSaga.Handle(classificationEvent, NullLogger<FileProcessingSaga>.Instance);
            var structuredResult = await _extractStructuredHandler.Handle(structuredCommand, CancellationToken.None);
            var failureEvent = structuredResult.Should().BeOfType<FileProcessingFailedEvent>().Subject;
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            persistedSaga = await LoadSagaAsync(saga.Id);
            persistedSaga.Handle(failureEvent, NullLogger<FileProcessingSaga>.Instance);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();

            return (saga.Id, failureEvent);
        }

        public Task<FileProcessingSaga> LoadSagaAsync(Guid sagaId)
            => Db.SagaStates.SingleAsync(x => x.Id == sagaId);

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            SqliteConnection.ClearAllPools();

            if (Directory.Exists(RootPath))
                Directory.Delete(RootPath, recursive: true);
        }
    }
}
