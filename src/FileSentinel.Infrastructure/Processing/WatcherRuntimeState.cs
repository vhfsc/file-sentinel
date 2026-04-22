using FileSentinel.Application.Configuration;

namespace FileSentinel.Infrastructure.Processing;

public sealed class WatcherRuntimeState
{
    private readonly object _lock = new();
    private WatcherOptions? _activeOptions;

    public WatcherRuntimeState(bool autoStartOnHostStart = false)
    {
        AutoStartOnHostStart = autoStartOnHostStart;
    }

    public bool AutoStartOnHostStart { get; }

    public WatcherOptions? GetActiveOptions()
    {
        lock (_lock)
        {
            return _activeOptions is null ? null : Clone(_activeOptions);
        }
    }

    public void Activate(WatcherOptions options)
    {
        lock (_lock)
        {
            _activeOptions = Clone(options);
        }
    }

    public void Deactivate()
    {
        lock (_lock)
        {
            _activeOptions = null;
        }
    }

    public static WatcherOptions Clone(WatcherOptions options)
        => new()
        {
            SourceFolder = options.SourceFolder,
            ProcessedFolder = options.ProcessedFolder,
            FailedFolder = options.FailedFolder,
            IgnorePatterns = [.. options.IgnorePatterns],
            DebounceMilliseconds = options.DebounceMilliseconds,
            IncludeSubdirectories = options.IncludeSubdirectories,
            ExcludeFolders = [.. options.ExcludeFolders],
            AllowedExtensions = [.. options.AllowedExtensions],
            KeepFilesInPlace = options.KeepFilesInPlace,
            AutoStartOnLaunch = options.AutoStartOnLaunch
        };
}