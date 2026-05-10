using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Infrastructure.Skills;
using FileSentinel.Infrastructure.Webhooks;
using Microsoft.Extensions.Logging;

namespace FileSentinel.Infrastructure.Processing;

public class FileStoredSideEffectHandler
{
    private readonly IProcessedFileRepository _repository;
    private readonly WebhookService _webhookService;
    private readonly ILearningService _learningService;
    private readonly ISkillRegistry _skillRegistry;
    private readonly ILogger<FileStoredSideEffectHandler> _logger;

    public FileStoredSideEffectHandler(
        IProcessedFileRepository repository,
        WebhookService webhookService,
        ILearningService learningService,
        ISkillRegistry skillRegistry,
        ILogger<FileStoredSideEffectHandler> logger)
    {
        _repository = repository;
        _webhookService = webhookService;
        _learningService = learningService;
        _skillRegistry = skillRegistry;
        _logger = logger;
    }

    public async Task Handle(FileStoredEvent @event, CancellationToken ct)
    {
        var processedFile = await _repository.GetByIdAsync(@event.ProcessedFileId, ct);
        if (processedFile is null)
        {
            _logger.LogWarning("Stored file {ProcessedFileId} was not found for side effects", @event.ProcessedFileId);
            return;
        }

        try
        {
            await _webhookService.NotifyFileProcessedAsync(processedFile, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Webhook notification failed for {ProcessedFileId}", @event.ProcessedFileId);
        }

        if (string.IsNullOrEmpty(processedFile.StructuredDataJson) || processedFile.StructuredDataJson == "{}")
            return;

        try
        {
            var canonicalDocumentType = SkillDocumentTypeResolver.ResolveCanonicalDocumentType(
                _skillRegistry,
                processedFile.DocumentType) ?? processedFile.DocumentType;

            await _learningService.LearnFromSuccessfulProcessingAsync(canonicalDocumentType, processedFile.StructuredDataJson, ct);
            if (_skillRegistry.GetSkillNameForDocumentType(canonicalDocumentType) is null)
            {
                var created = await _learningService.AutoCreateSkillFromExtractionAsync(processedFile, ct);
                if (created)
                    _logger.LogInformation("Auto-created skill for new type: {Type}", canonicalDocumentType);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Learning feedback failed for {ProcessedFileId}", @event.ProcessedFileId);
        }
    }
}

public class FileProcessingFailureSideEffectHandler
{
    private readonly WebhookService _webhookService;
    private readonly ILogger<FileProcessingFailureSideEffectHandler> _logger;

    public FileProcessingFailureSideEffectHandler(
        WebhookService webhookService,
        ILogger<FileProcessingFailureSideEffectHandler> logger)
    {
        _webhookService = webhookService;
        _logger = logger;
    }

    public async Task Handle(FileProcessingFailedEvent @event, CancellationToken ct)
    {
        try
        {
            await _webhookService.NotifyFileFailedAsync(@event.FilePath, @event.Error, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Webhook failure notification failed for {FilePath}", @event.FilePath);
        }
    }
}

public class MoveToFailedFolderHandler
{
    private readonly FileProcessingPipeline _pipeline;

    public MoveToFailedFolderHandler(FileProcessingPipeline pipeline)
    {
        _pipeline = pipeline;
    }

    public void Handle(MoveToFailedFolderCommand command)
    {
        _pipeline.MoveToFailed(command.FilePath, command.Error);
    }
}
