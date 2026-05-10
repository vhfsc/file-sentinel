using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Infrastructure.Data;
using FileSentinel.Infrastructure.Llm;
using FileSentinel.Infrastructure.Processing;
using FileSentinel.Infrastructure.Processing.Extractors;
using FileSentinel.Infrastructure.Rag;
using FileSentinel.Infrastructure.Skills;
using FileSentinel.Infrastructure.VectorStore;
using FileSentinel.Infrastructure.Webhooks;
using Wolverine.EntityFrameworkCore;

namespace FileSentinel.Infrastructure;

public static class ServiceRegistration
{
    public static IServiceCollection AddFileSentinelInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Options binding with startup validation 
        services.AddOptionsWithValidateOnStart<LlmOptions>()
            .Bind(configuration.GetSection(LlmOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptionsWithValidateOnStart<ProcessingOptions>()
            .Bind(configuration.GetSection(ProcessingOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptionsWithValidateOnStart<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptionsWithValidateOnStart<WatcherOptions>()
            .Bind(configuration.GetSection(WatcherOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptionsWithValidateOnStart<RagOptions>()
            .Bind(configuration.GetSection(RagOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptionsWithValidateOnStart<ServiceOptions>()
            .Bind(configuration.GetSection(ServiceOptions.Section))
            .ValidateDataAnnotations();
        services.AddOptions<WebhookOptions>()
            .Bind(configuration.GetSection(WebhookOptions.Section));

        // EF Core
        var storagePath = AppPathResolver.ResolveFromAppBase(
            configuration["Storage:DatabasePath"] ?? "./data/filesentinel.db");
        var dbDir = Path.GetDirectoryName(storagePath);
        if (!string.IsNullOrEmpty(dbDir)) Directory.CreateDirectory(dbDir);

        services.AddDbContextWithWolverineIntegration<ApplicationDbContext>(opts =>
            opts.UseSqlite($"Data Source={storagePath}"));

        // Repository
        services.AddScoped<IProcessedFileRepository, ProcessedFileRepository>();

        // LLM
        services.AddSingleton<ILlmProviderFactory, LlmProviderFactory>();
        services.AddSingleton<ILlmService>(sp => sp.GetRequiredService<ILlmProviderFactory>().CreateLlmService());
        services.AddSingleton<IEmbeddingService>(sp => sp.GetRequiredService<ILlmProviderFactory>().CreateEmbeddingService());

        // Vector Store
        services.AddSingleton<IVectorStore, SqliteVectorStore>();

        // File Processing
        services.AddSingleton<IFileTypeDetector, FileTypeDetector>();
        services.AddSingleton<ISystemLoadMonitor, SystemLoadMonitor>();
        services.AddSingleton<IContentExtractor, TextContentExtractor>();
        services.AddSingleton<IContentExtractor, PdfContentExtractor>();
        services.AddSingleton<IContentExtractor, DocxContentExtractor>();
        services.AddSingleton<IContentExtractor, SpreadsheetContentExtractor>();
        services.AddSingleton<IContentExtractor, ImageContentExtractor>();
        services.AddScoped<SmartChunkingService>();
        services.AddSingleton<PipelineMetrics>();
        services.AddSingleton<FileProcessingNotifications>();
        services.AddScoped<FileProcessingPipeline>();

        // Skills
        services.AddSingleton<ISkillRegistry, FileSkillRegistry>();
        services.AddScoped<ILearningService, LearningService>();

        // RAG
        services.AddScoped<DataExtractionAgent>();
        services.AddScoped<VisionQAExtractor>();
        services.AddScoped<RagQueryHandler>();

        // Webhooks
        services.AddSingleton<WebhookService>();

        // File Watcher
        services.AddSingleton<FileWatcherService>();
        services.AddHostedService(sp => sp.GetRequiredService<FileWatcherService>());

        return services;
    }
}
