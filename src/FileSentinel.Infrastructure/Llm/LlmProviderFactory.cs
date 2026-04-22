using FluentResults;
using LLama;
using LLama.Abstractions;
using LLama.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OllamaSharp;
using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Llm;

public class LlmProviderFactory : ILlmProviderFactory
{
    private readonly LlmOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<LlmProviderFactory> _logger;

    public LlmProviderFactory(IOptions<LlmOptions> options, ILoggerFactory loggerFactory)
    {
        _options = options.Value;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<LlmProviderFactory>();
    }

    public ILlmService CreateLlmService()
    {
        _logger.LogInformation("Creating LLM service for provider {Provider}, model {Model}",
            _options.Provider, _options.TextModel);
        var (textClient, visionClient) = CreateChatClients();

        // Pass Ollama URL and vision model for direct HTTP vision calls
        var ollamaUrl = _options.Provider == LlmProviderType.Ollama ? _options.OllamaUrl : null;
        var visionModel = _options.Provider == LlmProviderType.Ollama ? _options.VisionModel : null;

        return new MeaiLlmService(textClient, visionClient,
            _loggerFactory.CreateLogger<MeaiLlmService>(),
            ollamaUrl, visionModel, _options.OllamaContextSize);
    }

    public IEmbeddingService CreateEmbeddingService()
    {
        _logger.LogInformation("Creating embedding service for model {Model}", _options.EmbeddingModel);
        var generator = CreateEmbeddingGenerator();
        return new MeaiEmbeddingService(generator,
            _loggerFactory.CreateLogger<MeaiEmbeddingService>());
    }

    public Task<Result<string>> TestConnectionAsync(CancellationToken ct = default)
        => TestConnectionAsync(_options.OllamaUrl, _options.TextModel, ct);

    public async Task<Result<string>> TestConnectionAsync(string url, string model, CancellationToken ct = default)
    {
        _logger.LogInformation("Testing connection to {Provider} at {Url} with model {Model}",
            _options.Provider, url, model);
        try
        {
            if (_options.Provider == LlmProviderType.Ollama)
            {
                // First test basic HTTP connectivity
                using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var healthResponse = await httpClient.GetAsync($"{url.TrimEnd('/')}/api/tags", ct);
                healthResponse.EnsureSuccessStatusCode();
                _logger.LogDebug("Ollama API reachable at {Url}", url);
            }

            var client = new OllamaApiClient(new Uri(url), model);
            var response = await client.GetResponseAsync("Say hello in one word.", cancellationToken: ct);
            _logger.LogInformation("Connection test succeeded: {Response}", response.Text);
            return Result.Ok(response.Text);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP connection failed to {Url}: {Message}", url, ex.Message);
            return Result.Fail($"Connection test failed: cannot reach {url} - {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Connection test failed for {Provider} at {Url}", _options.Provider, url);
            return Result.Fail($"Connection test failed: {ex.Message}");
        }
    }

    public Task<Result<IReadOnlyList<string>>> ListModelsAsync(CancellationToken ct = default)
        => ListModelsAsync(_options.OllamaUrl, ct);

    public async Task<Result<IReadOnlyList<string>>> ListModelsAsync(string url, CancellationToken ct = default)
    {
        _logger.LogInformation("Listing models from {Url}", url);
        try
        {
            if (_options.Provider == LlmProviderType.Ollama)
            {
                var client = new OllamaApiClient(new Uri(url));
                var models = await client.ListLocalModelsAsync(ct);
                var names = models.Select(m => m.Name).ToList();
                _logger.LogInformation("Found {Count} models: {Models}", names.Count, string.Join(", ", names));
                return Result.Ok<IReadOnlyList<string>>(names);
            }

            return Result.Ok<IReadOnlyList<string>>(new List<string> { _options.TextModel });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to list models from {Url}", url);
            return Result.Fail<IReadOnlyList<string>>($"Failed to list models: {ex.Message}");
        }
    }

    private (IChatClient textClient, IChatClient? visionClient) CreateChatClients()
    {
        _logger.LogDebug("Creating chat clients for provider {Provider}", _options.Provider);
        return _options.Provider switch
        {
            LlmProviderType.Ollama => CreateOllamaClients(),
            LlmProviderType.OpenAi => CreateOpenAiClients(),
            LlmProviderType.LlamaSharp => CreateLlamaSharpClients(),
            _ => throw new NotSupportedException($"Provider {_options.Provider} is not supported")
        };
    }

    private (IChatClient, IChatClient?) CreateOllamaClients()
    {
        // Vision models need much longer timeouts (image processing can take 2-5 minutes on slow hardware)
        var textHttpClient = new HttpClient { BaseAddress = new Uri(_options.OllamaUrl), Timeout = TimeSpan.FromSeconds(300) };
        var textClient = new OllamaApiClient(textHttpClient, _options.TextModel);

        IChatClient? visionClient = null;
        if (_options.UseSeparateModels && !string.IsNullOrEmpty(_options.VisionModel))
        {
            var visionHttpClient = new HttpClient { BaseAddress = new Uri(_options.OllamaUrl), Timeout = TimeSpan.FromSeconds(600) };
            visionClient = new OllamaApiClient(visionHttpClient, _options.VisionModel);
        }

        return (textClient, visionClient);
    }

    private (IChatClient, IChatClient?) CreateOpenAiClients()
    {
        var apiKey = _options.OpenAiApiKey ?? throw new InvalidOperationException("OpenAI API key is required");
        OpenAI.OpenAIClient openAiClient;

        if (!string.IsNullOrEmpty(_options.OpenAiUrl))
        {
            var clientOptions = new OpenAI.OpenAIClientOptions { Endpoint = new Uri(_options.OpenAiUrl) };
            openAiClient = new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential(apiKey), clientOptions);
        }
        else
        {
            openAiClient = new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential(apiKey));
        }

        var textClient = openAiClient.GetChatClient(_options.TextModel).AsIChatClient();

        IChatClient? visionClient = null;
        if (_options.UseSeparateModels && !string.IsNullOrEmpty(_options.VisionModel))
            visionClient = openAiClient.GetChatClient(_options.VisionModel).AsIChatClient();

        return (textClient, visionClient);
    }

    private IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator()
    {
        _logger.LogDebug("Creating embedding generator for provider {Provider}, model {Model}",
            _options.Provider, _options.EmbeddingModel);
        return _options.Provider switch
        {
            LlmProviderType.Ollama =>
                new OllamaApiClient(new Uri(_options.OllamaUrl), _options.EmbeddingModel),
            LlmProviderType.OpenAi =>
                CreateOpenAiEmbeddingGenerator(),
            LlmProviderType.LlamaSharp =>
                CreateLlamaSharpEmbeddingGenerator(),
            _ => throw new NotSupportedException($"Provider {_options.Provider} is not supported for embeddings")
        };
    }

    private IEmbeddingGenerator<string, Embedding<float>> CreateOpenAiEmbeddingGenerator()
    {
        var apiKey = _options.OpenAiApiKey ?? throw new InvalidOperationException("OpenAI API key is required");
        OpenAI.OpenAIClient openAiClient;

        if (!string.IsNullOrEmpty(_options.OpenAiUrl))
        {
            var clientOptions = new OpenAI.OpenAIClientOptions { Endpoint = new Uri(_options.OpenAiUrl) };
            openAiClient = new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential(apiKey), clientOptions);
        }
        else
        {
            openAiClient = new OpenAI.OpenAIClient(new System.ClientModel.ApiKeyCredential(apiKey));
        }

        return openAiClient.GetEmbeddingClient(_options.EmbeddingModel).AsIEmbeddingGenerator();
    }

    private string ResolveModelPath(string? fileNameOverride = null)
    {
        var fileName = fileNameOverride ?? _options.ModelFileName;
        if (string.IsNullOrEmpty(fileName))
            throw new InvalidOperationException(
                "LlamaSharp ModelFileName is required. Set Llm:ModelFileName in settings to the GGUF file name.");

        var path = Path.Combine(_options.ModelDirectory, fileName);
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"Model file not found: {path}. Download a GGUF model to the models directory.", path);

        return path;
    }

    private (IChatClient, IChatClient?) CreateLlamaSharpClients()
    {
        var modelPath = ResolveModelPath();
        _logger.LogInformation("Loading LlamaSharp model from {Path}, GpuLayers={Gpu}, ContextSize={Ctx}",
            modelPath, _options.GpuLayerCount, _options.ContextSize);

        var modelParams = new ModelParams(modelPath)
        {
            ContextSize = _options.ContextSize,
            GpuLayerCount = _options.GpuLayerCount,
        };

        var weights = LLamaWeights.LoadFromFile(modelParams);
        var context = weights.CreateContext(modelParams);
        var executor = new StatelessExecutor(weights, modelParams, _loggerFactory.CreateLogger("LlamaSharp"));
        var textClient = executor.AsChatClient();

        // LlamaSharp doesn't support separate vision models
        return (textClient, null);
    }

    private IEmbeddingGenerator<string, Embedding<float>> CreateLlamaSharpEmbeddingGenerator()
    {
        var embeddingFile = _options.EmbeddingModelFileName ?? _options.ModelFileName;
        var modelPath = ResolveModelPath(embeddingFile);
        _logger.LogInformation("Loading LlamaSharp embedding model from {Path}", modelPath);

        var modelParams = new ModelParams(modelPath)
        {
            ContextSize = _options.ContextSize,
            GpuLayerCount = _options.GpuLayerCount,
            Embeddings = true,
        };

        var weights = LLamaWeights.LoadFromFile(modelParams);
        var embedder = new LLamaEmbedder(weights, modelParams, _loggerFactory.CreateLogger("LlamaSharpEmbeddings"));
        return embedder;
    }
}
