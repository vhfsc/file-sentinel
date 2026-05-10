using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using FileSentinel.Infrastructure;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Wolverine;
using Wolverine.EntityFrameworkCore;
using Wolverine.Runtime;
using Wolverine.Sqlite;

namespace FileSentinel.Console;

public class Program
{
    public static async Task<int> Main(string[] args)
    {
        var isServiceMode = args.Contains("--service");
        var isTestRag = args.Contains("--test-rag");

        // Configure Serilog — only write to Console in service mode (no TUI)
        var logConfig = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
            .Filter.ByExcluding(logEvent =>
                logEvent.Properties.TryGetValue("SourceContext", out var sourceContext)
                && sourceContext.ToString().Contains("Microsoft.EntityFrameworkCore.Model.Validation", StringComparison.Ordinal)
                && logEvent.RenderMessage().Contains("SQLite does not support schemas", StringComparison.Ordinal))
            .Enrich.FromLogContext()
            .WriteTo.File("logs/filesentinel-.log",
                rollingInterval: RollingInterval.Day,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}");

        if (isServiceMode)
            logConfig.WriteTo.Console();
        if (isTestRag)
            logConfig.WriteTo.Console();

        Log.Logger = logConfig.CreateLogger();

        try
        {
            var builder = Host.CreateApplicationBuilder(args);
            var appSettingsPath = AppSettingsFile.GetPath();
            builder.Configuration.AddJsonFile(appSettingsPath, optional: true, reloadOnChange: true);

            var storagePath = AppPathResolver.ResolveFromAppBase(
                builder.Configuration["Storage:DatabasePath"] ?? "./data/filesentinel.db");
            var sqliteConnectionString = $"Data Source={storagePath}";

            builder.Services.AddWolverine(ExtensionDiscovery.ManualOnly, opts =>
            {
                opts.ApplicationAssembly = typeof(Application.Features.FileProcessing.Commands.ProcessFileCommand).Assembly;
                opts.Discovery.IncludeAssembly(typeof(FileSentinel.Infrastructure.Processing.FileProcessingPipeline).Assembly);
                opts.PersistMessagesWithSqlite(sqliteConnectionString);
                opts.UseEntityFrameworkCoreTransactions();
                opts.UseEntityFrameworkCoreWolverineManagedMigrations();
                opts.Policies.UseDurableLocalQueues();
                opts.Policies.UseDurableOutboxOnAllSendingEndpoints();
            });

            builder.Services.UseSerilog(Log.Logger);
            builder.Services.AddSingleton(new WatcherRuntimeState(isServiceMode));
            builder.Services.AddFileSentinelInfrastructure(builder.Configuration);

            // Configure as Windows Service or Linux systemd when in service mode
            if (isServiceMode)
            {
                if (OperatingSystem.IsWindows())
                    builder.Services.AddWindowsService(options => options.ServiceName = "FileSentinel");
                else if (OperatingSystem.IsLinux())
                    builder.Services.AddSystemd();
            }

            var host = builder.Build();

            // Run EF migrations
            using (var scope = host.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Database.MigrateAsync();
            }

            await host.RebuildAllEnvelopeStorageAsync();

            if (isServiceMode)
            {
                // Headless service mode — just run the host (FileWatcherService runs as BackgroundService)
                Log.Information("Starting in service mode");
                await host.RunAsync();
            }
            else if (isTestRag)
            {
                // RAG test CLI mode — interactive console for testing queries
                Log.Information("Starting in RAG test CLI mode");
                var cli = new RagTestCli(host.Services);
                var queryArg = args.SkipWhile(a => a != "--query").Skip(1).FirstOrDefault();
                await cli.RunAsync(queryArg);
            }
            else
            {
                // Interactive TUI mode — suppress all Console output to prevent TUI corruption
                System.Console.SetOut(TextWriter.Null);
                System.Console.SetError(TextWriter.Null);

                Log.Information("Starting in interactive mode");
                var isFirstRun = !File.Exists(appSettingsPath) || IsFirstRun(builder.Configuration);
                var app = new FileSentinelApp(host, isFirstRun);
                app.Run();
            }

            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly");
            System.Console.Error.WriteLine($"Fatal error: {ex.Message}");
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    private static bool IsFirstRun(IConfiguration config)
    {
        var watchFolder = config.GetValue<string>("Watcher:SourceFolder");
        return string.IsNullOrEmpty(watchFolder);
    }
}

internal static class SerilogExtensions
{
    public static IServiceCollection UseSerilog(this IServiceCollection services, Serilog.ILogger logger)
    {
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddFilter("Microsoft.EntityFrameworkCore.Model.Validation", LogLevel.Error);
            builder.AddSerilog(logger, dispose: false);
        });

        return services;
    }
}



