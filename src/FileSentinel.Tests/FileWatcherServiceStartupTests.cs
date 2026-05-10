using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Infrastructure;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Webhooks;
using FileSentinel.Application.Queries;

namespace FileSentinel.Tests;

[CollectionDefinition(nameof(AppSettingsFileCollection), DisableParallelization = true)]
public sealed class AppSettingsFileCollection : ICollectionFixture<AppSettingsFileFixture>;

public sealed class AppSettingsFileFixture;

[Collection(nameof(AppSettingsFileCollection))]
public sealed class FileWatcherServiceStartupTests : IDisposable
{
    private readonly string _watchFolder;
    private readonly string _appSettingsPath;
    private readonly string? _originalAppSettings;

    public FileWatcherServiceStartupTests()
    {
        _watchFolder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"filesentinel-watch-{Guid.NewGuid()}"))
            .FullName;
        _appSettingsPath = AppSettingsFile.GetPath();
        _originalAppSettings = File.Exists(_appSettingsPath)
            ? File.ReadAllText(_appSettingsPath)
            : null;
    }

    [Fact]
    public async Task StartAsync_InInteractiveMode_DoesNotAutoStartWatching()
    {
        AppSettingsFile.WriteSections((WatcherOptions.Section, CreateWatcherOptions(_watchFolder)));

        var (service, webhookService) = CreateService(autoStartOnHostStart: false, CreateWatcherOptions(_watchFolder));

        try
        {
            await service.StartAsync(CancellationToken.None);
            await Task.Delay(300);

            service.IsWatching.Should().BeFalse();
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await webhookService.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_InServiceMode_AutoStartsWatchingConfiguredFolder()
    {
        AppSettingsFile.WriteSections((WatcherOptions.Section, CreateWatcherOptions(_watchFolder)));

        var (service, webhookService) = CreateService(autoStartOnHostStart: true, CreateWatcherOptions(_watchFolder));

        try
        {
            await service.StartAsync(CancellationToken.None);

            var started = await WaitUntilAsync(() => service.IsWatching, TimeSpan.FromSeconds(2));

            started.Should().BeTrue();
            service.CurrentWatchFolder.Should().Be(_watchFolder);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await webhookService.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartWatching_UsesSavedWatcherSettingsInsteadOfStaleMonitorValues()
    {
        var savedOptions = CreateWatcherOptions(_watchFolder, keepFilesInPlace: false, processedFolder: "_done", failedFolder: "_bad");
        var staleOptions = CreateWatcherOptions(_watchFolder, keepFilesInPlace: true, processedFolder: "_processed", failedFolder: "_failed");

        AppSettingsFile.WriteSections((WatcherOptions.Section, savedOptions));

        var (service, webhookService) = CreateService(autoStartOnHostStart: false, staleOptions);

        try
        {
            await service.StartAsync(CancellationToken.None);
            service.StartWatching();

            service.IsWatching.Should().BeTrue();
            service.GetProcessedFolder().Should().Be(Path.Combine(_watchFolder, "_done"));
            service.GetFailedFolder().Should().Be(Path.Combine(_watchFolder, "_bad"));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await webhookService.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartWatching_SkipsTrackedUnchangedFilesDuringStartupScan()
    {
        var filePath = Path.Combine(_watchFolder, "existing.pdf");
        await File.WriteAllTextAsync(filePath, "already processed");
        var fileInfo = new FileInfo(filePath);

        AppSettingsFile.WriteSections((WatcherOptions.Section, CreateWatcherOptions(_watchFolder)));

        var snapshots = new[]
        {
            new TrackedFileSnapshot(filePath, fileInfo.Length, DateTime.UtcNow.AddMinutes(1))
        };

        var (service, webhookService) = CreateService(autoStartOnHostStart: false, CreateWatcherOptions(_watchFolder), snapshots);

        try
        {
            await service.StartAsync(CancellationToken.None);
            service.StartWatching();

            service.QueuedCount.Should().Be(0);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await webhookService.DisposeAsync();
        }
    }

    public void Dispose()
    {
        if (_originalAppSettings is null)
        {
            if (File.Exists(_appSettingsPath))
                File.Delete(_appSettingsPath);
        }
        else
        {
            File.WriteAllText(_appSettingsPath, _originalAppSettings);
        }

        if (Directory.Exists(_watchFolder))
            Directory.Delete(_watchFolder, recursive: true);
    }

    private static WatcherOptions CreateWatcherOptions(
        string sourceFolder,
        bool keepFilesInPlace = true,
        string processedFolder = "_processed",
        string failedFolder = "_failed")
        => new()
        {
            SourceFolder = sourceFolder,
            ProcessedFolder = processedFolder,
            FailedFolder = failedFolder,
            IgnorePatterns = [".*", "Thumbs.db", "desktop.ini"],
            DebounceMilliseconds = 50,
            IncludeSubdirectories = false,
            ExcludeFolders = ["_processed", "_failed"],
            AllowedExtensions = [],
            KeepFilesInPlace = keepFilesInPlace
        };

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var startedAt = DateTime.UtcNow;
        while (DateTime.UtcNow - startedAt < timeout)
        {
            if (condition())
                return true;

            await Task.Delay(50);
        }

        return condition();
    }

    private static (FileWatcherService Service, WebhookService WebhookService) CreateService(
        bool autoStartOnHostStart,
        WatcherOptions watcherOptions,
        IReadOnlyList<TrackedFileSnapshot>? trackedFiles = null)
    {
        var scopeFactory = Substitute.For<IServiceScopeFactory>();
        var scope = Substitute.For<IServiceScope>();
        var serviceProvider = Substitute.For<IServiceProvider>();
        var loadMonitor = Substitute.For<ISystemLoadMonitor>();
        var repository = Substitute.For<IProcessedFileRepository>();
        var webhookService = new WebhookService(Options.Create(new WebhookOptions()), NullLogger<WebhookService>.Instance);
        var optionsMonitor = new StaticOptionsMonitor<WatcherOptions>(watcherOptions);

        repository.GetTrackedFileSnapshotsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TrackedFileSnapshot>>(trackedFiles ?? []));

        serviceProvider.GetService(typeof(IProcessedFileRepository)).Returns(repository);
        scope.ServiceProvider.Returns(serviceProvider);
        scopeFactory.CreateScope().Returns(scope);

        var service = new FileWatcherService(
            scopeFactory,
            loadMonitor,
            webhookService,
            optionsMonitor,
            new WatcherRuntimeState(autoStartOnHostStart),
            Options.Create(new ProcessingOptions { PollIntervalSeconds = 1 }),
            NullLogger<FileWatcherService>.Instance);

        return (service, webhookService);
    }

    private sealed class StaticOptionsMonitor<TOptions>(TOptions currentValue) : IOptionsMonitor<TOptions>
    {
        public TOptions CurrentValue { get; private set; } = currentValue;

        public TOptions Get(string? name) => CurrentValue;

        public IDisposable OnChange(Action<TOptions, string?> listener) => EmptyDisposable.Instance;
    }

    private sealed class EmptyDisposable : IDisposable
    {
        public static EmptyDisposable Instance { get; } = new();

        public void Dispose() { }
    }
}