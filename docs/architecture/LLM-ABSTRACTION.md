# File Sentinel — LLM Abstraction Layer (Provider-Agnostic)

**Date:** 2026-04-12  
**References:** ADR-017 (AI Integration), Microsoft.Extensions.AI

---

## 1. Design Goal

**The application code MUST NEVER reference OllamaSharp, OpenAI SDK, or LlamaSharp directly.**

All LLM interactions go through `Microsoft.Extensions.AI` interfaces (`IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>`). Provider-specific implementations live in `FileSentinel.Infrastructure/LlmProviders/` and are resolved at runtime via a factory pattern based on user configuration.

```
Application Layer          Infrastructure Layer
┌─────────────┐           ┌──────────────────────────────────┐
│ ILlmService │◄──────────│  OllamaLlmProvider               │
│             │           │  (OllamaSharp → IChatClient)      │
│ IEmbedding  │           ├──────────────────────────────────┤
│ Service     │◄──────────│  OpenAiLlmProvider               │
│             │           │  (OpenAI SDK → IChatClient)       │
│             │           ├──────────────────────────────────┤
│             │◄──────────│  LlamaSharpLlmProvider           │
│             │           │  (LlamaSharp → IChatClient)       │
└─────────────┘           └──────────────────────────────────┘
```

---

## 2. Application Interfaces

These interfaces live in `FileSentinel.Application/Common/Interfaces/`:

```csharp
// ILlmService.cs — the primary abstraction for all LLM calls
namespace FileSentinel.Application.Common.Interfaces;

public interface ILlmService
{
    /// <summary>
    /// Generate a text response from a system prompt + user message.
    /// </summary>
    Task<string> GenerateAsync(
        string systemPrompt, 
        string userMessage, 
        float temperature = 0.0f, 
        CancellationToken ct = default);

    /// <summary>
    /// Generate a structured JSON response. The LLM is instructed to output valid JSON.
    /// </summary>
    Task<string> GenerateJsonAsync(
        string systemPrompt, 
        string userMessage, 
        CancellationToken ct = default);

    /// <summary>
    /// Generate a response that includes vision analysis of an image.
    /// Falls back to text-only if the provider doesn't support vision.
    /// </summary>
    Task<string> GenerateWithVisionAsync(
        string systemPrompt, 
        string userMessage, 
        byte[] imageBytes, 
        string mimeType, 
        CancellationToken ct = default);

    /// <summary>
    /// Conversational chat with history.
    /// </summary>
    Task<string> ChatAsync(
        IReadOnlyList<ChatMessage> history, 
        float temperature = 0.3f, 
        CancellationToken ct = default);

    /// <summary>Whether the current provider/model supports vision (image input).</summary>
    bool SupportsVision { get; }
    
    /// <summary>Currently active model name for logging/display.</summary>
    string ModelName { get; }
    
    /// <summary>The provider type (for display in UI).</summary>
    string ProviderName { get; }
}

// IEmbeddingService.cs
namespace FileSentinel.Application.Common.Interfaces;

public interface IEmbeddingService
{
    /// <summary>Generate embedding vector for a single text.</summary>
    Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct = default);

    /// <summary>Generate embeddings for multiple texts (batch for efficiency).</summary>
    Task<float[][]> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts, CancellationToken ct = default);

    /// <summary>Embedding dimension size (e.g., 768 for nomic-embed-text).</summary>
    int Dimensions { get; }
}

// ILlmProviderFactory.cs — creates the right provider from config
namespace FileSentinel.Application.Common.Interfaces;

public interface ILlmProviderFactory
{
    ILlmService Create(LlmOptions options);
    IEmbeddingService CreateEmbedding(LlmOptions options);
    
    /// <summary>Test connectivity to the configured provider.</summary>
    Task<Result<string>> TestConnectionAsync(LlmOptions options, CancellationToken ct = default);
    
    /// <summary>List available models from the provider.</summary>
    Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(LlmOptions options, CancellationToken ct = default);
    
    /// <summary>Pull/download a model (Ollama pull or LlamaSharp download).</summary>
    Task<Result> DownloadModelAsync(
        LlmOptions options, string modelName, 
        IProgress<ModelDownloadProgress>? progress = null, 
        CancellationToken ct = default);
}

// Supporting types
public record ModelInfo(string Name, long SizeBytes, bool SupportsVision, bool IsDownloaded);
public record ModelDownloadProgress(string ModelName, long BytesDownloaded, long TotalBytes, double Percentage);

public record ChatMessage(ChatRole Role, string Content, byte[]? ImageBytes = null, string? MimeType = null);

public enum ChatRole { System, User, Assistant }
```

---

## 3. Provider Implementations

### 3.1 Ollama Provider (via OllamaSharp + Microsoft.Extensions.AI)

```csharp
// Infrastructure/LlmProviders/OllamaLlmProvider.cs
namespace FileSentinel.Infrastructure.LlmProviders;

using Microsoft.Extensions.AI;
using OllamaSharp;

public class OllamaLlmProvider : ILlmService
{
    private readonly IChatClient _textClient;
    private readonly IChatClient? _visionClient;
    private readonly IGpuGate _gpuGate;
    private readonly ILogger<OllamaLlmProvider> _logger;
    private readonly string _modelName;
    private readonly bool _supportsVision;

    public OllamaLlmProvider(
        LlmOptions options, 
        IGpuGate gpuGate,
        ILogger<OllamaLlmProvider> logger)
    {
        _gpuGate = gpuGate;
        _logger = logger;
        _modelName = options.TextModel;
        
        var httpClient = new HttpClient 
        { 
            BaseAddress = new Uri(options.Url),
            Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds)
        };

        // Text model client
        _textClient = new ChatClientBuilder(new OllamaApiClient(httpClient, options.TextModel))
            .UseFunctionInvocation()
            .Build();

        // Vision model client (separate if configured)
        if (options.UseSeparateModels && !string.IsNullOrEmpty(options.VisionModel))
        {
            _visionClient = new ChatClientBuilder(
                new OllamaApiClient(httpClient, options.VisionModel))
                .Build();
            _supportsVision = true;
        }
        else
        {
            // Check if the text model name suggests vision support
            _supportsVision = options.TextModel.Contains("vl", StringComparison.OrdinalIgnoreCase) 
                           || options.TextModel.Contains("vision", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string ModelName => _modelName;
    public string ProviderName => "Ollama";
    public bool SupportsVision => _supportsVision;

    public async Task<string> GenerateAsync(
        string systemPrompt, string userMessage, float temperature, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userMessage)
            };

            var options = new ChatOptions { Temperature = temperature };
            var response = await _textClient.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> GenerateJsonAsync(
        string systemPrompt, string userMessage, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt + "\n\nRespond with valid JSON only. No markdown code fences."),
                new(ChatRole.User, userMessage)
            };

            var options = new ChatOptions 
            { 
                Temperature = 0.0f,
                ResponseFormat = ChatResponseFormat.Json
            };
            
            var response = await _textClient.GetResponseAsync(messages, options, ct);
            var text = response.Text ?? "{}";
            
            // Strip markdown code fences if present (common with small models)
            return CleanJsonResponse(text);
        }, ct);
    }

    public async Task<string> GenerateWithVisionAsync(
        string systemPrompt, string userMessage, 
        byte[] imageBytes, string mimeType, CancellationToken ct)
    {
        if (!SupportsVision)
        {
            _logger.LogWarning("Vision requested but model {Model} does not support it. " +
                "Falling back to text-only analysis", _modelName);
            return await GenerateAsync(systemPrompt, 
                userMessage + "\n\n[Image was provided but current model doesn't support vision]", 
                0.0f, ct);
        }

        return await _gpuGate.RunAsync(async () =>
        {
            var client = _visionClient ?? _textClient;
            
            var imageContent = new ImageContent(imageBytes, mimeType);
            var userParts = new List<AIContent>
            {
                new TextContent(userMessage),
                imageContent
            };

            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userParts)
            };

            var options = new ChatOptions { Temperature = 0.0f };
            var response = await client.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> ChatAsync(
        IReadOnlyList<Application.Common.Interfaces.ChatMessage> history,
        float temperature, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = history.Select(m => new Microsoft.Extensions.AI.ChatMessage(
                m.Role switch
                {
                    Application.Common.Interfaces.ChatRole.System => ChatRole.System,
                    Application.Common.Interfaces.ChatRole.User => ChatRole.User,
                    Application.Common.Interfaces.ChatRole.Assistant => ChatRole.Assistant,
                    _ => ChatRole.User
                },
                m.Content
            )).ToList();

            var options = new ChatOptions { Temperature = temperature };
            var response = await _textClient.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    private static string CleanJsonResponse(string text)
    {
        text = text.Trim();
        if (text.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            text = text[7..];
        else if (text.StartsWith("```"))
            text = text[3..];
        if (text.EndsWith("```"))
            text = text[..^3];
        return text.Trim();
    }
}
```

### 3.2 OpenAI-Compatible Provider

```csharp
// Infrastructure/LlmProviders/OpenAiLlmProvider.cs
namespace FileSentinel.Infrastructure.LlmProviders;

using Microsoft.Extensions.AI;
using OpenAI;

public class OpenAiLlmProvider : ILlmService
{
    private readonly IChatClient _textClient;
    private readonly IChatClient? _visionClient;
    private readonly IGpuGate _gpuGate;  // Optional for cloud, but keeps interface consistent
    private readonly ILogger<OpenAiLlmProvider> _logger;
    
    public OpenAiLlmProvider(LlmOptions options, IGpuGate gpuGate, ILogger<OpenAiLlmProvider> logger)
    {
        _gpuGate = gpuGate;
        _logger = logger;
        ModelName = options.TextModel;

        // OpenAI SDK with custom endpoint support (Azure OpenAI, LocalAI, LMStudio, etc.)
        var clientOptions = new OpenAIClientOptions();
        if (!string.IsNullOrEmpty(options.Url) && options.Url != "https://api.openai.com")
        {
            clientOptions.Endpoint = new Uri(options.Url);
        }

        var openAiClient = new OpenAIClient(
            new System.ClientModel.ApiKeyCredential(options.ApiKey ?? ""),
            clientOptions);

        _textClient = openAiClient
            .GetChatClient(options.TextModel)
            .AsIChatClient();

        if (options.UseSeparateModels && !string.IsNullOrEmpty(options.VisionModel))
        {
            _visionClient = openAiClient
                .GetChatClient(options.VisionModel)
                .AsIChatClient();
        }
        
        // OpenAI models generally support vision (gpt-4o, etc.)
        SupportsVision = true;
    }

    public string ModelName { get; }
    public string ProviderName => "OpenAI Compatible";
    public bool SupportsVision { get; }

    // Implementation follows same pattern as OllamaLlmProvider
    // but uses OpenAI's IChatClient instead
    
    public async Task<string> GenerateAsync(
        string systemPrompt, string userMessage, float temperature, CancellationToken ct)
    {
        // For cloud providers, GPU gate acts as a concurrency limiter
        // (prevents excessive API costs from parallel calls)
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userMessage)
            };
            var options = new ChatOptions { Temperature = temperature };
            var response = await _textClient.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> GenerateJsonAsync(
        string systemPrompt, string userMessage, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt + "\n\nRespond with valid JSON only."),
                new(ChatRole.User, userMessage)
            };
            var options = new ChatOptions 
            { 
                Temperature = 0.0f,
                ResponseFormat = ChatResponseFormat.Json
            };
            var response = await _textClient.GetResponseAsync(messages, options, ct);
            return response.Text ?? "{}";
        }, ct);
    }

    public async Task<string> GenerateWithVisionAsync(
        string systemPrompt, string userMessage,
        byte[] imageBytes, string mimeType, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var client = _visionClient ?? _textClient;
            var userParts = new List<AIContent>
            {
                new TextContent(userMessage),
                new ImageContent(imageBytes, mimeType)
            };
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userParts)
            };
            var options = new ChatOptions { Temperature = 0.0f };
            var response = await client.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> ChatAsync(
        IReadOnlyList<Application.Common.Interfaces.ChatMessage> history,
        float temperature, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = history.Select(m => new Microsoft.Extensions.AI.ChatMessage(
                m.Role switch
                {
                    Application.Common.Interfaces.ChatRole.System => ChatRole.System,
                    Application.Common.Interfaces.ChatRole.User => ChatRole.User,
                    _ => ChatRole.Assistant
                }, m.Content)).ToList();
            var response = await _textClient.GetResponseAsync(messages, 
                new ChatOptions { Temperature = temperature }, ct);
            return response.Text ?? "";
        }, ct);
    }
}
```

### 3.3 LlamaSharp Provider (Embedded, No External Dependencies)

```csharp
// Infrastructure/LlmProviders/LlamaSharpLlmProvider.cs
namespace FileSentinel.Infrastructure.LlmProviders;

using LLama;
using LLama.Common;
using Microsoft.Extensions.AI;

/// <summary>
/// Fully embedded LLM provider using LlamaSharp.
/// No Ollama or external API required — the model runs in-process.
/// Suitable for non-technical end users who don't want to install Ollama.
/// </summary>
public class LlamaSharpLlmProvider : ILlmService, IDisposable
{
    private readonly LLamaWeights _model;
    private readonly LLamaContext _context;
    private readonly IChatClient _chatClient;
    private readonly IGpuGate _gpuGate;
    private readonly ILogger<LlamaSharpLlmProvider> _logger;

    public LlamaSharpLlmProvider(
        LlmOptions options, 
        IGpuGate gpuGate,
        ILogger<LlamaSharpLlmProvider> logger)
    {
        _gpuGate = gpuGate;
        _logger = logger;
        ModelName = options.TextModel;
        ProviderName = "LlamaSharp (Embedded)";

        var modelPath = ResolveModelPath(options);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Model file not found: {modelPath}. Run the wizard to download models.");

        var parameters = new ModelParams(modelPath)
        {
            GpuLayerCount = options.GpuLayers,  // -1 = all on GPU
            ContextSize = 4096,
            Seed = 42,
        };

        _model = LLamaWeights.LoadFromFile(parameters);
        _context = _model.CreateContext(parameters);
        
        // LlamaSharp implements IChatClient via Microsoft.Extensions.AI
        _chatClient = new LLamaChatClient(_context);

        // Vision support depends on the model architecture
        SupportsVision = options.TextModel.Contains("vl", StringComparison.OrdinalIgnoreCase)
                      || options.TextModel.Contains("vision", StringComparison.OrdinalIgnoreCase);
    }

    public string ModelName { get; }
    public string ProviderName { get; }
    public bool SupportsVision { get; }

    public async Task<string> GenerateAsync(
        string systemPrompt, string userMessage, float temperature, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userMessage)
            };
            var options = new ChatOptions { Temperature = temperature };
            var response = await _chatClient.GetResponseAsync(messages, options, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> GenerateJsonAsync(
        string systemPrompt, string userMessage, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt + "\n\nRespond with valid JSON only. No extra text."),
                new(ChatRole.User, userMessage)
            };
            var options = new ChatOptions { Temperature = 0.0f };
            var response = await _chatClient.GetResponseAsync(messages, options, ct);
            var text = response.Text ?? "{}";
            // LlamaSharp doesn't have native JSON mode, so we clean up
            return CleanJsonResponse(text);
        }, ct);
    }

    public async Task<string> GenerateWithVisionAsync(
        string systemPrompt, string userMessage,
        byte[] imageBytes, string mimeType, CancellationToken ct)
    {
        if (!SupportsVision)
        {
            _logger.LogWarning("Vision requested but LlamaSharp model does not support it");
            return await GenerateAsync(systemPrompt,
                userMessage + "\n\n[Image provided but model doesn't support vision]",
                0.0f, ct);
        }

        // LlamaSharp multimodal support via LLaVA integration
        return await _gpuGate.RunAsync(async () =>
        {
            var userParts = new List<AIContent>
            {
                new TextContent(userMessage),
                new ImageContent(imageBytes, mimeType)
            };
            var messages = new List<Microsoft.Extensions.AI.ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userParts)
            };
            var response = await _chatClient.GetResponseAsync(messages, 
                new ChatOptions { Temperature = 0.0f }, ct);
            return response.Text ?? "";
        }, ct);
    }

    public async Task<string> ChatAsync(
        IReadOnlyList<Application.Common.Interfaces.ChatMessage> history,
        float temperature, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var messages = history.Select(m => new Microsoft.Extensions.AI.ChatMessage(
                m.Role switch
                {
                    Application.Common.Interfaces.ChatRole.System => ChatRole.System,
                    Application.Common.Interfaces.ChatRole.User => ChatRole.User,
                    _ => ChatRole.Assistant
                }, m.Content)).ToList();
            var response = await _chatClient.GetResponseAsync(messages,
                new ChatOptions { Temperature = temperature }, ct);
            return response.Text ?? "";
        }, ct);
    }

    private string ResolveModelPath(LlmOptions options)
    {
        var modelDir = options.LlamaSharp.ModelDirectory;
        // Look for a GGUF file matching the model name
        var modelFile = Directory.GetFiles(modelDir, "*.gguf")
            .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f)
                .Contains(options.TextModel.Replace(":", "-"), StringComparison.OrdinalIgnoreCase));
        return modelFile ?? Path.Combine(modelDir, options.TextModel.Replace(":", "-") + ".gguf");
    }

    private static string CleanJsonResponse(string text)
    {
        text = text.Trim();
        if (text.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            text = text[7..];
        else if (text.StartsWith("```"))
            text = text[3..];
        if (text.EndsWith("```"))
            text = text[..^3];
        return text.Trim();
    }

    public void Dispose()
    {
        _context?.Dispose();
        _model?.Dispose();
    }
}
```

### 3.4 Model Download Service (for LlamaSharp)

```csharp
// Infrastructure/LlmProviders/ModelDownloadService.cs
namespace FileSentinel.Infrastructure.LlmProviders;

/// <summary>
/// Downloads GGUF model files from Hugging Face or direct URLs.
/// Used by the wizard when LlamaSharp provider is selected.
/// </summary>
public class ModelDownloadService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<ModelDownloadService> _logger;

    public ModelDownloadService(HttpClient httpClient, ILogger<ModelDownloadService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<Result<string>> DownloadModelAsync(
        ModelDefinition model, 
        string destinationDir,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDir);
        
        var fileName = Path.GetFileName(new Uri(model.Url).LocalPath);
        var destPath = Path.Combine(destinationDir, fileName);
        
        if (File.Exists(destPath))
        {
            _logger.LogInformation("Model already downloaded: {Path}", destPath);
            return Result.Ok(destPath);
        }

        var tempPath = destPath + ".download";
        
        try
        {
            using var response = await _httpClient.GetAsync(model.Url, 
                HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? -1;
            
            await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(tempPath, FileMode.Create, 
                FileAccess.Write, FileShare.None, 81920);

            var buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                totalRead += bytesRead;
                
                progress?.Report(new ModelDownloadProgress(
                    model.Name, totalRead, totalBytes,
                    totalBytes > 0 ? (double)totalRead / totalBytes * 100 : -1));
            }

            // Rename temp to final only on success
            File.Move(tempPath, destPath);
            
            _logger.LogInformation("Model downloaded: {Path} ({Size:N0} bytes)", destPath, totalRead);
            return Result.Ok(destPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to download model {Model}", model.Name);
            // Clean up partial download
            if (File.Exists(tempPath))
                File.Delete(tempPath);
            return Result.Fail($"Download failed: {ex.Message}");
        }
    }

    public IReadOnlyList<DownloadedModel> GetDownloadedModels(string modelDirectory)
    {
        if (!Directory.Exists(modelDirectory))
            return [];

        return Directory.GetFiles(modelDirectory, "*.gguf")
            .Select(f => new DownloadedModel(
                Path.GetFileNameWithoutExtension(f),
                f,
                new FileInfo(f).Length))
            .ToList();
    }
}

public record DownloadedModel(string Name, string Path, long SizeBytes);
```

### 3.5 Provider Factory

```csharp
// Infrastructure/LlmProviders/LlmProviderFactory.cs
namespace FileSentinel.Infrastructure.LlmProviders;

public class LlmProviderFactory : ILlmProviderFactory
{
    private readonly IGpuGate _gpuGate;
    private readonly ILoggerFactory _loggerFactory;

    public LlmProviderFactory(IGpuGate gpuGate, ILoggerFactory loggerFactory)
    {
        _gpuGate = gpuGate;
        _loggerFactory = loggerFactory;
    }

    public ILlmService Create(LlmOptions options)
    {
        return options.Provider.ToLowerInvariant() switch
        {
            "ollama" => new OllamaLlmProvider(options, _gpuGate,
                _loggerFactory.CreateLogger<OllamaLlmProvider>()),
            
            "openai" => new OpenAiLlmProvider(options, _gpuGate,
                _loggerFactory.CreateLogger<OpenAiLlmProvider>()),
            
            "llamasharp" => new LlamaSharpLlmProvider(options, _gpuGate,
                _loggerFactory.CreateLogger<LlamaSharpLlmProvider>()),
            
            _ => throw new ArgumentException($"Unknown LLM provider: {options.Provider}. " +
                "Supported: OpenAI, Ollama, LlamaSharp")
        };
    }

    public IEmbeddingService CreateEmbedding(LlmOptions options)
    {
        return options.Provider.ToLowerInvariant() switch
        {
            "ollama" => new OllamaEmbeddingProvider(options, _gpuGate,
                _loggerFactory.CreateLogger<OllamaEmbeddingProvider>()),
            
            "openai" => new OpenAiEmbeddingProvider(options,
                _loggerFactory.CreateLogger<OpenAiEmbeddingProvider>()),
            
            "llamasharp" => new LlamaSharpEmbeddingProvider(options,
                _loggerFactory.CreateLogger<LlamaSharpEmbeddingProvider>()),
            
            _ => throw new ArgumentException($"Unknown LLM provider: {options.Provider}")
        };
    }

    public async Task<Result<string>> TestConnectionAsync(
        LlmOptions options, CancellationToken ct)
    {
        try
        {
            switch (options.Provider.ToLowerInvariant())
            {
                case "ollama":
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                    {
                        var response = await http.GetAsync($"{options.Url}/api/tags", ct);
                        return response.IsSuccessStatusCode 
                            ? Result.Ok("Ollama is running") 
                            : Result.Fail($"Ollama returned {response.StatusCode}");
                    }
                
                case "openai":
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                    {
                        http.DefaultRequestHeaders.Authorization = 
                            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.ApiKey);
                        var url = options.Url?.TrimEnd('/') + "/v1/models";
                        var response = await http.GetAsync(url, ct);
                        return response.IsSuccessStatusCode
                            ? Result.Ok("OpenAI API connected")
                            : Result.Fail($"API returned {response.StatusCode}");
                    }
                
                case "llamasharp":
                    var modelPath = Path.Combine(options.LlamaSharp.ModelDirectory, "*.gguf");
                    var hasModels = Directory.Exists(options.LlamaSharp.ModelDirectory) 
                                && Directory.GetFiles(options.LlamaSharp.ModelDirectory, "*.gguf").Length > 0;
                    return hasModels
                        ? Result.Ok("LlamaSharp models found")
                        : Result.Fail("No GGUF models found. Download models first.");
                
                default:
                    return Result.Fail($"Unknown provider: {options.Provider}");
            }
        }
        catch (Exception ex)
        {
            return Result.Fail($"Connection test failed: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        LlmOptions options, CancellationToken ct)
    {
        try
        {
            switch (options.Provider.ToLowerInvariant())
            {
                case "ollama":
                    var ollama = new OllamaSharp.OllamaApiClient(
                        new HttpClient { BaseAddress = new Uri(options.Url) });
                    var models = await ollama.ListLocalModelsAsync(ct);
                    return Result.Ok<IReadOnlyList<ModelInfo>>(
                        models.Select(m => new ModelInfo(
                            m.Name, m.Size,
                            m.Name.Contains("vl", StringComparison.OrdinalIgnoreCase),
                            true
                        )).ToList());

                case "llamasharp":
                    var downloaded = new ModelDownloadService(
                        new HttpClient(), 
                        _loggerFactory.CreateLogger<ModelDownloadService>())
                        .GetDownloadedModels(options.LlamaSharp.ModelDirectory);
                    
                    var available = options.LlamaSharp.AvailableModels
                        .Select(m => new ModelInfo(
                            m.Name, 0, m.SupportsVision,
                            downloaded.Any(d => d.Name.Contains(m.Name, StringComparison.OrdinalIgnoreCase))
                        )).ToList();
                    
                    return Result.Ok<IReadOnlyList<ModelInfo>>(available);

                default:
                    return Result.Ok<IReadOnlyList<ModelInfo>>(
                        [new ModelInfo(options.TextModel, 0, true, true)]);
            }
        }
        catch (Exception ex)
        {
            return Result.Fail<IReadOnlyList<ModelInfo>>($"Failed to list models: {ex.Message}");
        }
    }

    public async Task<Result> DownloadModelAsync(
        LlmOptions options, string modelName,
        IProgress<ModelDownloadProgress>? progress, CancellationToken ct)
    {
        switch (options.Provider.ToLowerInvariant())
        {
            case "ollama":
                var ollama = new OllamaSharp.OllamaApiClient(
                    new HttpClient { BaseAddress = new Uri(options.Url) });
                await foreach (var status in ollama.PullModelAsync(modelName, ct))
                {
                    progress?.Report(new ModelDownloadProgress(
                        modelName, status.Completed ?? 0, status.Total ?? 0,
                        status.Total > 0 ? (double)(status.Completed ?? 0) / status.Total.Value * 100 : 0));
                }
                return Result.Ok();

            case "llamasharp":
                var model = options.LlamaSharp.AvailableModels
                    .FirstOrDefault(m => m.Name.Equals(modelName, StringComparison.OrdinalIgnoreCase));
                if (model is null)
                    return Result.Fail($"Model '{modelName}' not in available models list");
                
                var downloadService = new ModelDownloadService(
                    new HttpClient(), _loggerFactory.CreateLogger<ModelDownloadService>());
                return await downloadService.DownloadModelAsync(
                    model, options.LlamaSharp.ModelDirectory, progress, ct);

            default:
                return Result.Fail("Model download not supported for this provider");
        }
    }
}
```

---

## 4. Embedding Providers

```csharp
// Infrastructure/LlmProviders/OllamaEmbeddingProvider.cs
public class OllamaEmbeddingProvider : IEmbeddingService
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;
    private readonly IGpuGate _gpuGate;

    public OllamaEmbeddingProvider(LlmOptions options, IGpuGate gpuGate, 
        ILogger<OllamaEmbeddingProvider> logger)
    {
        _gpuGate = gpuGate;
        var ollama = new OllamaSharp.OllamaApiClient(
            new HttpClient { BaseAddress = new Uri(options.Url) },
            options.EmbeddingModel);
        _generator = ollama.AsEmbeddingGenerator();
        Dimensions = 768; // nomic-embed-text default
    }

    public int Dimensions { get; }

    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct)
    {
        return await _gpuGate.RunAsync(async () =>
        {
            var result = await _generator.GenerateAsync(text, cancellationToken: ct);
            return result.Vector.ToArray();
        }, ct);
    }

    public async Task<float[][]> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts, CancellationToken ct)
    {
        // Process one at a time through GPU gate
        var results = new float[texts.Count][];
        for (int i = 0; i < texts.Count; i++)
        {
            results[i] = await GenerateEmbeddingAsync(texts[i], ct);
        }
        return results;
    }
}

// Infrastructure/LlmProviders/LlamaSharpEmbeddingProvider.cs
public class LlamaSharpEmbeddingProvider : IEmbeddingService, IDisposable
{
    private readonly LLamaWeights _model;
    private readonly LLamaEmbedder _embedder;
    private readonly IGpuGate _gpuGate;

    public LlamaSharpEmbeddingProvider(LlmOptions options, 
        ILogger<LlamaSharpEmbeddingProvider> logger)
    {
        // LlamaSharp can also produce embeddings from certain models
        var modelPath = Path.Combine(options.LlamaSharp.ModelDirectory,
            options.EmbeddingModel.Replace(":", "-") + ".gguf");
        
        var parameters = new ModelParams(modelPath)
        {
            GpuLayerCount = options.GpuLayers,
            Embeddings = true
        };

        _model = LLamaWeights.LoadFromFile(parameters);
        _embedder = new LLamaEmbedder(_model, parameters);
        Dimensions = (int)_model.EmbeddingSize;
    }

    public int Dimensions { get; }

    public async Task<float[]> GenerateEmbeddingAsync(string text, CancellationToken ct)
    {
        return await Task.Run(() => _embedder.GetEmbeddings(text), ct);
    }

    public async Task<float[][]> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts, CancellationToken ct)
    {
        var results = new float[texts.Count][];
        for (int i = 0; i < texts.Count; i++)
        {
            results[i] = await GenerateEmbeddingAsync(texts[i], ct);
        }
        return results;
    }

    public void Dispose()
    {
        _embedder?.Dispose();
        _model?.Dispose();
    }
}
```

---

## 5. Provider Comparison Matrix

| Feature | OpenAI Compatible | Ollama | LlamaSharp |
|---------|------------------|--------|------------|
| **Setup Complexity** | Low (API key) | Medium (install Ollama) | Low (wizard downloads) |
| **Privacy** | ❌ Data sent to cloud | ✅ Fully local | ✅ Fully local |
| **Model Quality** | ⭐⭐⭐⭐⭐ | ⭐⭐⭐ (local models) | ⭐⭐⭐ (same GGUF models) |
| **Vision Support** | ✅ (gpt-4o, etc.) | ✅ (qwen-vl, llava) | ⚠️ (limited models) |
| **JSON Mode** | ✅ Native | ✅ Native | ⚠️ Prompt-based |
| **Model Download** | N/A | `ollama pull` | Built-in downloader |
| **Memory Usage** | None (cloud) | Managed by Ollama | In-process (heavy) |
| **Hot Model Swap** | ✅ API param | ✅ Ollama manages | ❌ Requires restart |
| **Offline Usage** | ❌ | ✅ | ✅ |
| **Cost** | 💰 API fees | Free | Free |
| **Target User** | Developers | Technical users | Non-technical users |

---

## 6. Usage in Application Code

Application code never knows which provider is active:

```csharp
// Any handler or service just injects the interface
public class ClassifyDocumentHandler
{
    private readonly ILlmService _llm;
    private readonly ISkillRegistry _skills;

    public ClassifyDocumentHandler(ILlmService llm, ISkillRegistry skills)
    {
        _llm = llm;
        _skills = skills;
    }

    public async Task<Result<ClassificationResult>> Handle(
        ClassifyDocumentCommand command, CancellationToken ct)
    {
        var skill = _skills.GetInstructions("document-classifier");
        
        var json = await _llm.GenerateJsonAsync(
            systemPrompt: skill,
            userMessage: $"Classify this document:\n\n{command.ExtractedText}",
            ct: ct);

        var result = JsonSerializer.Deserialize<ClassificationResult>(json);
        return result is not null 
            ? Result.Ok(result) 
            : Result.Fail("Failed to parse classification result");
    }
}
```
