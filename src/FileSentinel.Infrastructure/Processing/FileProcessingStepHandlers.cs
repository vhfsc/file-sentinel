using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Application.Features.FileProcessing.Saga;
using FileSentinel.Application.Processing;
using FileSentinel.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Wolverine.Attributes;

namespace FileSentinel.Infrastructure.Processing;

public class DetectFileTypeHandler
{
    private readonly ApplicationDbContext _db;
    private readonly FileProcessingPipeline _pipeline;

    public DetectFileTypeHandler(ApplicationDbContext db, FileProcessingPipeline pipeline)
    {
        _db = db;
        _pipeline = pipeline;
    }

    public async Task<object> Handle(DetectFileTypeCommand command, CancellationToken ct)
    {
        var saga = await LoadStateAsync(command.SagaId, ct);
        if (saga is null)
            return new FileProcessingFailedEvent(
                command.SagaId,
                command.FilePath,
                "Detection",
                "Saga state not found",
                _pipeline.ShouldMoveToFailedFolder("Saga state not found", command.FilePath));

        var state = saga.ToState();
        var result = await _pipeline.DetectFileTypeAsync(state, command.ForceReprocess, ct);
        saga.Apply(state);
        if (result.IsFailed)
        {
            var error = result.Errors.First().Message;
            _pipeline.MarkFailed(state, "Detection", error);
            saga.Apply(state);
            return new FileProcessingFailedEvent(
                command.SagaId,
                command.FilePath,
                "Detection",
                error,
                _pipeline.ShouldMoveToFailedFolder(error, command.FilePath));
        }

        return new FileTypeIdentifiedEvent(command.SagaId, result.Value.Category, result.Value.MimeType, result.Value.FileHash);
    }

    private Task<FileProcessingSaga?> LoadStateAsync(Guid sagaId, CancellationToken ct)
        => _db.SagaStates.FirstOrDefaultAsync(x => x.Id == sagaId, ct);
}

public class ExtractFileContentHandler
{
    private readonly ApplicationDbContext _db;
    private readonly FileProcessingPipeline _pipeline;

    public ExtractFileContentHandler(ApplicationDbContext db, FileProcessingPipeline pipeline)
    {
        _db = db;
        _pipeline = pipeline;
    }

    public async Task<object> Handle(ExtractFileContentCommand command, CancellationToken ct)
    {
        var saga = await LoadStateAsync(command.SagaId, ct);
        if (saga is null)
            return new FileProcessingFailedEvent(
                command.SagaId,
                command.FilePath,
                "Extraction",
                "Saga state not found",
                _pipeline.ShouldMoveToFailedFolder("Saga state not found", command.FilePath));

        var state = saga.ToState();
        state.FileCategory = command.Category;
        var result = await _pipeline.ExtractContentAsync(state, ct);
        saga.Apply(state);
        if (result.IsFailed)
        {
            var error = result.Errors.First().Message;
            _pipeline.MarkFailed(state, "Extraction", error);
            saga.Apply(state);
            return new FileProcessingFailedEvent(
                command.SagaId,
                command.FilePath,
                "Extraction",
                error,
                _pipeline.ShouldMoveToFailedFolder(error, command.FilePath));
        }

        return new ExtractionCompletedEvent(command.SagaId, result.Value);
    }

    private Task<FileProcessingSaga?> LoadStateAsync(Guid sagaId, CancellationToken ct)
        => _db.SagaStates.FirstOrDefaultAsync(x => x.Id == sagaId, ct);
}

public class ClassifyDocumentHandler
{
    private readonly ApplicationDbContext _db;
    private readonly FileProcessingPipeline _pipeline;

    public ClassifyDocumentHandler(ApplicationDbContext db, FileProcessingPipeline pipeline)
    {
        _db = db;
        _pipeline = pipeline;
    }

    public async Task<ClassificationCompletedEvent> Handle(ClassifyDocumentCommand command, CancellationToken ct)
    {
        var saga = await LoadStateAsync(command.SagaId, ct)
            ?? throw new InvalidOperationException($"Saga state {command.SagaId} not found");

        var state = saga.ToState();
        state.ExtractedText = command.ExtractedText;
        state.FilePath = command.FilePath;

        var result = await _pipeline.ClassifyDocumentAsync(state, ct);
        saga.Apply(state);
        return new ClassificationCompletedEvent(command.SagaId, result.Type, result.Confidence, state.SkillName);
    }

    private Task<FileProcessingSaga?> LoadStateAsync(Guid sagaId, CancellationToken ct)
        => _db.SagaStates.FirstOrDefaultAsync(x => x.Id == sagaId, ct);
}

public class ExtractStructuredDataHandler
{
    private readonly ApplicationDbContext _db;
    private readonly FileProcessingPipeline _pipeline;

    public ExtractStructuredDataHandler(ApplicationDbContext db, FileProcessingPipeline pipeline)
    {
        _db = db;
        _pipeline = pipeline;
    }

    [MessageTimeout(900)]
    public async Task<object> Handle(ExtractStructuredDataCommand command, CancellationToken ct)
    {
        var saga = await LoadStateAsync(command.SagaId, ct);
        if (saga is null)
            return new FileProcessingFailedEvent(
                command.SagaId,
                command.FilePath,
                "StructuredExtraction",
                "Saga state not found",
                _pipeline.ShouldMoveToFailedFolder("Saga state not found", command.FilePath));

        var state = saga.ToState();
        state.ExtractedText = command.ExtractedText;
        state.FilePath = command.FilePath;
        state.DocumentType = command.DocumentType;
        state.SkillName = command.SkillName;

        try
        {
            var result = await _pipeline.ExtractStructuredDataAsync(state, ct);
            saga.Apply(state);
            return new StructuredDataExtractedEvent(
                command.SagaId,
                state.StructuredDataJson,
                state.ConfidenceDataJson,
                result.Summary,
                [.. result.Tags]);
        }
        catch (Exception ex)
        {
            var error = ex is OperationCanceledException
                ? "Structured extraction timed out or was cancelled before completion."
                : $"Structured extraction failed: {ex.Message}";

            _pipeline.MarkFailed(state, "StructuredExtraction", error);
            saga.Apply(state);
            return new FileProcessingFailedEvent(
                command.SagaId,
                state.FilePath,
                "StructuredExtraction",
                error,
                _pipeline.ShouldMoveToFailedFolder(error, state.FilePath));
        }
    }

    private Task<FileProcessingSaga?> LoadStateAsync(Guid sagaId, CancellationToken ct)
        => _db.SagaStates.FirstOrDefaultAsync(x => x.Id == sagaId, ct);
}

public class StoreProcessedFileHandler
{
    private readonly ApplicationDbContext _db;
    private readonly FileProcessingPipeline _pipeline;

    public StoreProcessedFileHandler(ApplicationDbContext db, FileProcessingPipeline pipeline)
    {
        _db = db;
        _pipeline = pipeline;
    }

    public async Task<object> Handle(StoreProcessedFileCommand command, CancellationToken ct)
    {
        var saga = await LoadStateAsync(command.SagaId, ct);
        if (saga is null)
            return new FileProcessingFailedEvent(
                command.SagaId,
                string.Empty,
                "Storage",
                "Saga state not found",
                _pipeline.ShouldMoveToFailedFolder("Saga state not found", string.Empty));

        var state = saga.ToState();
        var result = await _pipeline.StoreProcessedFileAsync(state, ct);
        saga.Apply(state);
        if (result.IsFailed)
        {
            var error = result.Errors.First().Message;
            _pipeline.MarkFailed(state, "Storage", error);
            saga.Apply(state);
            return new FileProcessingFailedEvent(
                command.SagaId,
                state.FilePath,
                "Storage",
                error,
                _pipeline.ShouldMoveToFailedFolder(error, state.FilePath));
        }

        return new FileStoredEvent(command.SagaId, result.Value.Id, state.FilePath);
    }

    private Task<FileProcessingSaga?> LoadStateAsync(Guid sagaId, CancellationToken ct)
        => _db.SagaStates.FirstOrDefaultAsync(x => x.Id == sagaId, ct);
}
