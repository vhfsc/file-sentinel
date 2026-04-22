using System;
using FileSentinel.Domain;

namespace FileSentinel.Application.Features.FileProcessing.Commands;

/// <summary>
/// Triggers a file processing run from the FileWatcherService or UI.
/// Currently implemented as a CQRS wrapper around FileProcessingPipeline,
/// awaiting a full Wolverine Saga refactor.
/// </summary>
public record ProcessFileCommand(string FilePath, bool ForceReprocess = false);
