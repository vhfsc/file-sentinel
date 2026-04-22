using FluentResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;

namespace FileSentinel.Infrastructure.Llm;

public class MeaiEmbeddingService : IEmbeddingService
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _generator;
    private readonly ILogger<MeaiEmbeddingService> _logger;

    public MeaiEmbeddingService(
        IEmbeddingGenerator<string, Embedding<float>> generator,
        ILogger<MeaiEmbeddingService> logger)
    {
        _generator = generator;
        _logger = logger;
    }

    public async Task<Result<float[]>> GenerateEmbeddingAsync(string text, CancellationToken ct = default)
    {
        try
        {
            var result = await _generator.GenerateAsync(text, cancellationToken: ct);
            var vector = result.Vector.ToArray();
            _logger.LogDebug("Generated embedding with {Dimensions} dimensions", vector.Length);
            return Result.Ok(vector);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Embedding generation failed");
            return Result.Fail<float[]>($"Embedding error: {ex.Message}");
        }
    }
}
