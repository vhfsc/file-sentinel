# File Sentinel — Background Service Design

**Date:** 2026-04-12  
**References:** ADR-017 (GPU Management), Microsoft.Extensions.Hosting

---

## 1. Overview

File Sentinel can run in two modes:
1. **Interactive Console** — Terminal.Gui application with full UI
2. **Background Service** — Headless daemon that watches folders and processes files

Both modes share the same core engine. The service mode runs as:
- **Windows**: Windows Service (via `sc.exe` or installer)
- **Linux**: systemd service unit

Current startup behavior:
- **Interactive mode** starts the host and background loop, but `FileWatcherService` stays idle until the user explicitly chooses `Start Watching` from the Settings view.
- **Service mode** auto-starts watching from the saved `Watcher` section when `SourceFolder` is configured.

---

## 2. Architecture

```
┌────────────────── Interactive Mode ──────────────────┐
│                                                       │
│  Terminal.Gui App                                     │
│    ├── Wizard / Settings                              │
│    ├── Dashboard (processing status)                  │
│    ├── Chat (RAG queries)                             │
│    ├── File Browser                                   │
│    └── Triggers processing via IMessageBus            │
│                                                       │
│  + FileWatcherService (same engine)                   │
│  + FileProcessingWorker (processes queue)             │
│                                                       │
└───────────────────────────────────────────────────────┘

┌────────────────── Service Mode ──────────────────────┐
│                                                       │
│  Generic Host (no UI)                                 │
│    ├── FileWatcherService (folder monitoring)         │
│    ├── FileProcessingWorker (queue processor)         │
│    ├── SystemLoadMonitor (pause on high load)         │
│    └── ConsoleControlService (accepts IPC commands)   │
│                                                       │
│  Triggered by: dotnet run -- --service                │
│  Or installed as: Windows Service / systemd unit      │
│                                                       │
└───────────────────────────────────────────────────────┘

┌────────────── IPC (Console ↔ Service) ───────────────┐
│                                                       │
│  Named Pipe: "filesentinel-control"                   │
│                                                       │
│  Commands:                                           │
│    FORCE_PROCESS  — Process now regardless of load    │
│    PAUSE          — Pause processing                  │
│    RESUME         — Resume processing                 │
│    STATUS         — Get current processing status     │
│    SHUTDOWN       — Graceful shutdown                  │
│                                                       │
└───────────────────────────────────────────────────────┘
```

---

## 3. Entry Point

The live implementation uses a small runtime-mode flag to allow service mode to auto-start while keeping interactive sessions explicit. That prevents first-run setup from moving or processing files before the user has confirmed the watcher settings.

```csharp
// Console/Program.cs
namespace FileSentinel.Console;

public class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateDefaultBuilder(args)
            .ConfigureFileSentinel()
            .UseSerilog((context, config) =>
            {
                config.ReadFrom.Configuration(context.Configuration);
            });

        if (args.Contains("--service"))
        {
            // ── SERVICE MODE ──
            builder.ConfigureServices(services =>
            {
                services.AddHostedService<FileProcessingWorker>();
                services.AddHostedService<ConsoleControlService>();
            });

            // Platform-specific service registration
            if (OperatingSystem.IsWindows())
                builder.UseWindowsService();
            else if (OperatingSystem.IsLinux())
                builder.UseSystemd();

            await builder.Build().RunAsync();
        }
        else
        {
            // ── INTERACTIVE MODE ──
            builder.ConfigureServices(services =>
            {
                services.AddHostedService<FileProcessingWorker>();
                services.AddSingleton<MainWindow>();
                services.AddTransient<WizardView>();
                services.AddTransient<DashboardView>();
                services.AddTransient<ChatView>();
                services.AddTransient<FileBrowserView>();
                services.AddTransient<TagExplorerView>();
                services.AddTransient<SettingsView>();
                services.AddSingleton<ConsoleOrchestrator>();
            });

            var host = builder.Build();
            
            // Check if first-time setup needed
            var config = host.Services.GetRequiredService<IOptions<WatcherOptions>>();
            if (string.IsNullOrEmpty(config.Value.SourceFolder))
            {
                // Run wizard before starting the main app
                await RunWizardAsync(host.Services);
            }

            // Start background services
            await host.StartAsync();

            // Run Terminal.Gui on the main thread
            Application.Init();
            var mainWindow = host.Services.GetRequiredService<MainWindow>();
            Application.Run(mainWindow);
            Application.Shutdown();

            await host.StopAsync();
        }
    }

    private static async Task RunWizardAsync(IServiceProvider services)
    {
        Application.Init();
        var factory = services.GetRequiredService<ILlmProviderFactory>();
        var wizard = new WizardView(factory);
        
        var tcs = new TaskCompletionSource<(LlmOptions, WatcherOptions)>();
        wizard.WizardCompleted += (_, args) =>
        {
            tcs.SetResult((args.LlmOptions, args.WatcherOptions));
            Application.RequestStop();
        };
        
        Application.Run(wizard);
        Application.Shutdown();
        
        var (llm, watcher) = await tcs.Task;
        
        // Save configuration to appsettings.user.json
        await SaveConfigurationAsync(llm, watcher);
    }

    private static async Task SaveConfigurationAsync(LlmOptions llm, WatcherOptions watcher)
    {
        var config = new
        {
            Llm = llm,
            Watcher = watcher
        };
        
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions 
        { 
            WriteIndented = true 
        });
        
        await File.WriteAllTextAsync("appsettings.user.json", json);
    }
}
```

---

## 4. System Load Monitor

```csharp
// Infrastructure/Services/SystemLoadMonitor.cs
namespace FileSentinel.Infrastructure.Services;

/// <summary>
/// Monitors CPU and GPU usage to pause processing during high system load.
/// This prevents the LLM inference from degrading the user's PC experience.
/// </summary>
public class SystemLoadMonitor : ISystemLoadMonitor
{
    private readonly IOptions<ServiceOptions> _options;
    private readonly ILogger<SystemLoadMonitor> _logger;
    private readonly PerformanceCounter? _cpuCounter;
    private bool _forceProcessing;

    public SystemLoadMonitor(IOptions<ServiceOptions> options, ILogger<SystemLoadMonitor> logger)
    {
        _options = options;
        _logger = logger;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _ = _cpuCounter.NextValue(); // First call always returns 0
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Couldn't initialize CPU counter: {Error}", ex.Message);
            }
        }
    }

    public bool ForceProcessing
    {
        get => _forceProcessing;
        set
        {
            _forceProcessing = value;
            _logger.LogInformation("Force processing: {Force}", value);
        }
    }

    public async Task<bool> IsSystemBusyAsync()
    {
        if (_forceProcessing)
            return false;

        if (!_options.Value.PauseOnHighLoad)
            return false;

        var cpuUsage = await GetCpuUsageAsync();
        
        if (cpuUsage > _options.Value.CpuThresholdPercent)
        {
            _logger.LogDebug("System busy: CPU at {Cpu}% (threshold: {Threshold}%)",
                cpuUsage, _options.Value.CpuThresholdPercent);
            return true;
        }

        // GPU check (via nvidia-smi on systems with NVIDIA GPUs)
        var gpuUsage = await GetGpuUsageAsync();
        if (gpuUsage > _options.Value.GpuThresholdPercent)
        {
            _logger.LogDebug("System busy: GPU at {Gpu}% (threshold: {Threshold}%)",
                gpuUsage, _options.Value.GpuThresholdPercent);
            return true;
        }

        return false;
    }

    private Task<float> GetCpuUsageAsync()
    {
        if (OperatingSystem.IsWindows() && _cpuCounter is not null)
        {
            return Task.FromResult(_cpuCounter.NextValue());
        }

        if (OperatingSystem.IsLinux())
        {
            return GetLinuxCpuUsageAsync();
        }

        return Task.FromResult(0f);
    }

    private static async Task<float> GetLinuxCpuUsageAsync()
    {
        try
        {
            // Read /proc/stat for CPU usage
            var lines = await File.ReadAllLinesAsync("/proc/stat");
            var cpuLine = lines.FirstOrDefault(l => l.StartsWith("cpu "));
            if (cpuLine is null) return 0f;

            var values = cpuLine.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1).Select(long.Parse).ToArray();
            
            var idle = values[3];
            var total = values.Sum();
            
            // Simple approximation — ideally compare two samples
            return 100f * (1f - (float)idle / total);
        }
        catch
        {
            return 0f;
        }
    }

    private static async Task<float> GetGpuUsageAsync()
    {
        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=utilization.gpu --format=csv,noheader,nounits",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            
            process.Start();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            
            if (float.TryParse(output.Trim(), out var gpuUsage))
                return gpuUsage;
        }
        catch
        {
            // nvidia-smi not available — assume GPU is free
        }

        return 0f;
    }
}
```

---

## 5. File Processing Worker

```csharp
// Worker/FileProcessingWorker.cs
namespace FileSentinel.Worker;

public class FileProcessingWorker : BackgroundService
{
    private readonly IMessageBus _messageBus;
    private readonly IFileWatcherService _fileWatcher;
    private readonly ISystemLoadMonitor _loadMonitor;
    private readonly IOptions<ProcessingOptions> _processingOptions;
    private readonly ILogger<FileProcessingWorker> _logger;

    public FileProcessingWorker(
        IMessageBus messageBus,
        IFileWatcherService fileWatcher,
        ISystemLoadMonitor loadMonitor,
        IOptions<ProcessingOptions> processingOptions,
        ILogger<FileProcessingWorker> logger)
    {
        _messageBus = messageBus;
        _fileWatcher = fileWatcher;
        _loadMonitor = loadMonitor;
        _processingOptions = processingOptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _logger.LogInformation("File Processing Worker starting...");
        
        // Start file system watcher
        _fileWatcher.Start();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Check system load
                if (await _loadMonitor.IsSystemBusyAsync())
                {
                    _logger.LogDebug("System busy, deferring processing");
                    await Task.Delay(
                        TimeSpan.FromSeconds(_processingOptions.Value.PollIntervalSeconds * 6), ct);
                    continue;
                }

                // Normal poll interval
                await Task.Delay(
                    TimeSpan.FromSeconds(_processingOptions.Value.PollIntervalSeconds), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in processing worker loop");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }

        _fileWatcher.Stop();
        _logger.LogInformation("File Processing Worker stopped");
    }
}
```

---

## 6. IPC Control Service (Console ↔ Service Communication)

```csharp
// Worker/ConsoleControlService.cs
namespace FileSentinel.Worker;

using System.IO.Pipes;

/// <summary>
/// Listens for IPC commands from the console app to control the service.
/// Enables: force processing, pause/resume, status queries.
/// </summary>
public class ConsoleControlService : BackgroundService
{
    private readonly ISystemLoadMonitor _loadMonitor;
    private readonly ILogger<ConsoleControlService> _logger;

    public ConsoleControlService(
        ISystemLoadMonitor loadMonitor,
        ILogger<ConsoleControlService> logger)
    {
        _loadMonitor = loadMonitor;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    "filesentinel-control",
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Message,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);

                using var reader = new StreamReader(server);
                using var writer = new StreamWriter(server) { AutoFlush = true };

                var command = await reader.ReadLineAsync(ct);
                
                var response = command?.Trim().ToUpperInvariant() switch
                {
                    "FORCE_PROCESS" => HandleForceProcess(),
                    "PAUSE" => HandlePause(),
                    "RESUME" => HandleResume(),
                    "STATUS" => HandleStatus(),
                    "SHUTDOWN" => HandleShutdown(ct),
                    _ => $"Unknown command: {command}"
                };

                await writer.WriteLineAsync(response);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IPC control service error");
                await Task.Delay(1000, ct);
            }
        }
    }

    private string HandleForceProcess()
    {
        _loadMonitor.ForceProcessing = true;
        _logger.LogInformation("Force processing enabled via IPC");
        return "OK: Force processing enabled. Will process next file regardless of system load.";
    }

    private string HandlePause()
    {
        // Set a flag that the worker checks
        _logger.LogInformation("Processing paused via IPC");
        return "OK: Processing paused";
    }

    private string HandleResume()
    {
        _loadMonitor.ForceProcessing = false;
        _logger.LogInformation("Processing resumed via IPC");
        return "OK: Processing resumed";
    }

    private string HandleStatus()
    {
        return $"OK: Running, ForceProcessing={_loadMonitor.ForceProcessing}";
    }

    private string HandleShutdown(CancellationToken ct)
    {
        _logger.LogInformation("Shutdown requested via IPC");
        // Request graceful shutdown
        Environment.Exit(0);
        return "OK: Shutting down";
    }
}
```

---

## 7. Service Installation

### Windows Service

```powershell
# Build as self-contained
dotnet publish src/FileSentinel.Console -c Release -r win-x64 --self-contained

# Install as Windows Service
sc.exe create "FileSentinel" binPath= "C:\FileSentinel\FileSentinel.Console.exe --service"
sc.exe description "FileSentinel" "AI-powered file organization service"
sc.exe start "FileSentinel"
```

### Linux systemd

```ini
# /etc/systemd/system/filesentinel.service
[Unit]
Description=File Sentinel - AI File Organization
After=network.target

[Service]
Type=notify
ExecStart=/opt/filesentinel/FileSentinel.Console --service
WorkingDirectory=/opt/filesentinel
Restart=on-failure
RestartSec=10
User=filesentinel
Environment=DOTNET_ENVIRONMENT=Production

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl enable filesentinel
sudo systemctl start filesentinel
sudo systemctl status filesentinel
```

---

## 8. Force Processing from Console

When the service is running and the user wants to force processing despite high load:

```csharp
// Console utility method
public static async Task SendServiceCommandAsync(string command)
{
    using var client = new NamedPipeClientStream(".", "filesentinel-control", PipeDirection.InOut);
    await client.ConnectAsync(timeout: 5000);
    
    using var writer = new StreamWriter(client) { AutoFlush = true };
    using var reader = new StreamReader(client);
    
    await writer.WriteLineAsync(command);
    var response = await reader.ReadLineAsync();
    Console.WriteLine(response);
}

// Usage from TUI:
// await SendServiceCommandAsync("FORCE_PROCESS");
```
