using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;
using FileSentinel.Domain;
using FluentResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Processing;
using FileSentinel.Application.Queries;
using FileSentinel.Application.Features.FileProcessing.Commands;
using FileSentinel.Infrastructure;
using FileSentinel.Infrastructure.Skills;
using FileSentinel.Infrastructure.Webhooks;

namespace FileSentinel.Infrastructure.Processing;

public class FileWatcherService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ISystemLoadMonitor _loadMonitor;
    private readonly WebhookService _webhookService;
    private readonly IOptionsMonitor<WatcherOptions> _optionsMonitor;
    private readonly WatcherRuntimeState _runtimeState;
    private readonly ProcessingOptions _processingOptions;
    private readonly ILogger<FileWatcherService> _logger;
    private readonly FileProcessingNotifications? _notifications;
    private FileSystemWatcher? _watcher;
    private readonly FileQueue _pending;
    private readonly SemaphoreSlim _processingLock = new(1, 1);
    private volatile bool _isProcessing;

    public event Action<string>? OnFileDetected;
    public event Action<string, bool, string?>? OnFileProcessed;
    public event Action<FileProcessingState>? OnProcessingStateChanged;

    public bool IsWatching { get; private set; }
    public bool IsProcessing => _isProcessing;
    public int QueuedCount => _pending.Count;
    public string? CurrentWatchFolder { get; private set; }

    public FileWatcherService(
        IServiceScopeFactory scopeFactory,
        ISystemLoadMonitor loadMonitor,
        WebhookService webhookService,
        IOptionsMonitor<WatcherOptions> optionsMonitor,
        WatcherRuntimeState runtimeState,
        IOptions<ProcessingOptions> processingOptions,
        ILogger<FileWatcherService> logger,
        FileProcessingNotifications? notifications = null)
    {
        _scopeFactory = scopeFactory;
        _loadMonitor = loadMonitor;
        _webhookService = webhookService;
        _optionsMonitor = optionsMonitor;
        _runtimeState = runtimeState;
        _processingOptions = processingOptions.Value;
        _logger = logger;
        _notifications = notifications;
        _pending = new FileQueue();

        if (_notifications is not null)
        {
            _notifications.FileProcessed += HandleFileProcessedNotification;
            _notifications.ProcessingStateChanged += HandleProcessingStateNotification;
        }
    }

    public string GetProcessedFolder()
    {
        var options = GetWatcherOptions();
        return GetProcessedFolder(options);
    }

    public string GetFailedFolder()
    {
        var options = GetWatcherOptions();
        return GetFailedFolder(options);
    }

    public void StartWatching(string? folderOverride = null)
    {
        var options = LoadConfiguredWatcherOptions();
        var folder = folderOverride ?? options.SourceFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            _logger.LogWarning("Watch folder does not exist: {Folder}", folder);
            return;
        }

        StopWatching();
        options.SourceFolder = folder;
        _runtimeState.Activate(options);
        CurrentWatchFolder = folder;

        if (!options.KeepFilesInPlace)
        {
            Directory.CreateDirectory(GetProcessedFolder(options));
            Directory.CreateDirectory(GetFailedFolder(options));
        }

        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = options.IncludeSubdirectories,
            EnableRaisingEvents = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };

        _watcher.Created += OnCreated;
        _watcher.Renamed += OnRenamed;

        IsWatching = true;
        _logger.LogInformation("Watching {Folder} (recursive={Recursive})", folder, options.IncludeSubdirectories);

        var searchOption = options.IncludeSubdirectories
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;

        var trackedFiles = LoadTrackedFileIndex();
        var enqueuedCount = 0;
        var skippedCount = 0;

        foreach (var file in Directory.EnumerateFiles(folder, "*", searchOption))
        {
            if (ShouldIgnore(file, options))
                continue;

            if (ShouldSkipTrackedFileOnStartup(file, trackedFiles))
            {
                skippedCount++;
                continue;
            }

            _pending.Enqueue(file);
            enqueuedCount++;
        }

        _logger.LogInformation(
            "Startup scan complete: enqueued {Enqueued} files, skipped {Skipped} unchanged tracked files",
            enqueuedCount,
            skippedCount);
    }

    public void StopWatching()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        IsWatching = false;
        CurrentWatchFolder = null;
        _runtimeState.Deactivate();
    }

    public void EnqueueFile(string filePath) => _pending.Enqueue(filePath);

    /// <summary>
    /// Force reprocess a file — removes old DB record and vector data, then reprocesses.
    /// </summary>
    public void EnqueueForReprocessing(string filePath, string? preferredDocumentType = null)
    {
        lock (_forceReprocess)
        {
            _forceReprocess.Add(filePath);

            if (string.IsNullOrWhiteSpace(preferredDocumentType))
                _preferredReprocessTypes.Remove(filePath);
            else
                _preferredReprocessTypes[filePath] = preferredDocumentType.Trim();
        }

        _pending.EnqueueForce(filePath);
    }

    private readonly HashSet<string> _forceReprocess = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _preferredReprocessTypes = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("File watcher background service started");

        var startupOptions = LoadConfiguredWatcherOptions();
        var shouldAutoStart = _runtimeState.AutoStartOnHostStart || (startupOptions?.AutoStartOnLaunch == true);
        if (shouldAutoStart
            && !string.IsNullOrEmpty(startupOptions.SourceFolder)
            && Directory.Exists(startupOptions.SourceFolder))
            StartWatching();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!IsWatching)
                {
                    await Task.Delay(250, stoppingToken);
                    continue;
                }

                if (_isProcessing)
                {
                    await Task.Delay(250, stoppingToken);
                    continue;
                }

                if (_pending.TryDequeue(out var filePath))
                {
                    if (await _loadMonitor.IsSystemBusyAsync(stoppingToken))
                    {
                        _pending.Enqueue(filePath);
                        await Task.Delay(5000, stoppingToken);
                        continue;
                    }

                    if (!File.Exists(filePath))
                    {
                        _logger.LogDebug("File no longer exists, skipping: {File}", filePath);
                        continue;
                    }

                    _isProcessing = true;
                    await ProcessFileInScopeAsync(filePath, stoppingToken);
                }
                else
                {
                    await Task.Delay(_processingOptions.PollIntervalSeconds * 1000, stoppingToken);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _isProcessing = false;
                _logger.LogError(ex, "Error in file watcher loop");
                await Task.Delay(5000, stoppingToken);
            }
        }

        StopWatching();
        _logger.LogInformation("File watcher background service stopped");
    }

    private async Task ProcessFileInScopeAsync(string filePath, CancellationToken ct)
    {
        _logger.LogInformation("Processing file: {File}", filePath);

        var forceReprocess = false;
        string? preferredDocumentType = null;
        lock (_forceReprocess)
        {
            forceReprocess = _forceReprocess.Remove(filePath);
            _preferredReprocessTypes.TryGetValue(filePath, out preferredDocumentType);
            _preferredReprocessTypes.Remove(filePath);
        }

        using var scope = _scopeFactory.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<Wolverine.IMessageBus>();

        try
        {
            await bus.PublishAsync(new FileDetectedEvent(
                filePath,
                Path.GetFileName(filePath),
                DateTime.UtcNow,
                forceReprocess,
                preferredDocumentType));
        }
        catch
        {
            _isProcessing = false;
            throw;
        }
    }

    private void OnCreated(object sender, FileSystemEventArgs e)
    {
        var options = GetWatcherOptions();
        if (ShouldIgnore(e.FullPath, options)) return;

        Task.Delay(options.DebounceMilliseconds).ContinueWith(_ =>
        {
            if (File.Exists(e.FullPath))
            {
                _pending.Enqueue(e.FullPath);
                _logger.LogDebug("New file detected: {File}", e.FullPath);
                OnFileDetected?.Invoke(e.FullPath);
            }
        });
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (ShouldIgnore(e.FullPath, GetWatcherOptions())) return;
        OnCreated(sender, e);
    }

    private WatcherOptions GetWatcherOptions()
        => _runtimeState.GetActiveOptions() ?? LoadConfiguredWatcherOptions();

    private WatcherOptions LoadConfiguredWatcherOptions()
        => AppSettingsFile.ReadSection<WatcherOptions>(WatcherOptions.Section)
           ?? WatcherRuntimeState.Clone(_optionsMonitor.CurrentValue);

    private Dictionary<string, TrackedFileSnapshot> LoadTrackedFileIndex()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
            var trackedFiles = repo.GetTrackedFileSnapshotsAsync().GetAwaiter().GetResult();

            return trackedFiles
                .Where(file => !string.IsNullOrWhiteSpace(file.OriginalFilePath))
                .GroupBy(file => file.OriginalFilePath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .OrderByDescending(file => file.ProcessedAt ?? DateTime.MinValue)
                        .First(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load tracked file index for startup scan; falling back to full scan");
            return new Dictionary<string, TrackedFileSnapshot>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static bool ShouldSkipTrackedFileOnStartup(
        string filePath,
        IReadOnlyDictionary<string, TrackedFileSnapshot> trackedFiles)
    {
        if (!trackedFiles.TryGetValue(filePath, out var trackedFile))
            return false;

        if (!trackedFile.ProcessedAt.HasValue)
            return false;

        var info = new FileInfo(filePath);
        if (!info.Exists || info.Length != trackedFile.FileSizeBytes)
            return false;

        return info.LastWriteTimeUtc <= trackedFile.ProcessedAt.Value.ToUniversalTime();
    }

    private string GetProcessedFolder(WatcherOptions options)
    {
        var watchFolder = CurrentWatchFolder ?? options.SourceFolder;
        return Path.IsPathRooted(options.ProcessedFolder)
            ? options.ProcessedFolder
            : Path.Combine(watchFolder, options.ProcessedFolder);
    }

    private string GetFailedFolder(WatcherOptions options)
    {
        var watchFolder = CurrentWatchFolder ?? options.SourceFolder;
        return Path.IsPathRooted(options.FailedFolder)
            ? options.FailedFolder
            : Path.Combine(watchFolder, options.FailedFolder);
    }

    private bool ShouldIgnore(string filePath, WatcherOptions options)
    {
        var name = Path.GetFileName(filePath);
        var dirPath = Path.GetDirectoryName(filePath) ?? "";

        if (options.IgnorePatterns.Any(p =>
            name.StartsWith(p.TrimEnd('*')) || name.Equals(p, StringComparison.OrdinalIgnoreCase)))
            return true;

        // Filter by allowed extensions if configured
        if (options.AllowedExtensions.Length > 0)
        {
            var ext = Path.GetExtension(filePath);
            if (!options.AllowedExtensions.Any(a =>
                string.Equals(a, ext, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        // Exclude processed/failed and any configured exclusion folders
        var watchBase = CurrentWatchFolder ?? options.SourceFolder;
        var excludedDirs = options.ExcludeFolders.AsEnumerable();
        if (!options.KeepFilesInPlace)
            excludedDirs = excludedDirs.Concat([Path.GetFileName(GetProcessedFolder(options)), Path.GetFileName(GetFailedFolder(options))]);
        var allExcluded = excludedDirs.Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var excluded in allExcluded)
        {
            var excludedPath = Path.Combine(watchBase, excluded);
            if (dirPath.StartsWith(excludedPath, StringComparison.OrdinalIgnoreCase))
                return true;
            // Also check if the file itself is directly in the excluded folder
            if (filePath.StartsWith(excludedPath, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private void HandleFileProcessedNotification(string filePath, bool success, string? error)
    {
        _isProcessing = false;
        OnFileProcessed?.Invoke(filePath, success, error);
    }

    private void HandleProcessingStateNotification(FileProcessingState state)
    {
        _isProcessing = state.Status is not Domain.ProcessingStatus.Completed and not Domain.ProcessingStatus.Failed;
        OnProcessingStateChanged?.Invoke(state);
    }

    private class FileQueue
    {
        private readonly Queue<string> _queue = new();
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new();

        public int Count { get { lock (_lock) return _queue.Count; } }

        public void Enqueue(string item)
        {
            lock (_lock)
            {
                if (_seen.Add(item))
                    _queue.Enqueue(item);
            }
        }

        /// <summary>Force enqueue — adds even if already seen (for reprocessing).</summary>
        public void EnqueueForce(string item)
        {
            lock (_lock)
            {
                _seen.Add(item);
                _queue.Enqueue(item);
            }
        }

        public bool TryDequeue(out string item)
        {
            lock (_lock)
            {
                if (_queue.Count > 0)
                {
                    item = _queue.Dequeue();
                    _seen.Remove(item);
                    return true;
                }
                item = "";
                return false;
            }
        }
    }
}

