using System;
using FileSentinel.Domain;

namespace FileSentinel.Application.Features.FileProcessing.Commands;

/// <summary>
/// Legacy direct-entry command for running FileProcessingPipeline without the persisted saga.
/// The watcher now publishes FileDetectedEvent into the Wolverine saga path instead.
/// </summary>
public record ProcessFileCommand(string FilePath, bool ForceReprocess = false);
