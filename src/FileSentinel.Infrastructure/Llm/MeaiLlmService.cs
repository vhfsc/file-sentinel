using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;

namespace FileSentinel.Infrastructure.Llm;

public class MeaiLlmService : ILlmService
{
    private readonly IChatClient _chatClient;
    private readonly IChatClient? _visionClient;
    private readonly ILogger<MeaiLlmService> _logger;
    private readonly string? _ollamaUrl;
    private readonly string? _visionModel;
    private readonly int _ollamaContextSize;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true) },
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    // Retry configuration
    private const int MaxRetries = 3;
    private static readonly int[] RetryDelaysMs = [1000, 3000, 8000]; // Exponential-ish backoff
    private static readonly HttpClient _visionHttpClient = new() { Timeout = TimeSpan.FromMinutes(15) };

    public MeaiLlmService(IChatClient chatClient, IChatClient? visionClient,
        ILogger<MeaiLlmService> logger,
        string? ollamaUrl = null, string? visionModel = null,
        int ollamaContextSize = 8192)
    {
        _chatClient = chatClient;
        _visionClient = visionClient;
        _logger = logger;
        _ollamaUrl = ollamaUrl;
        _visionModel = visionModel;
        _ollamaContextSize = ollamaContextSize;
    }

    public async Task<Result<string>> GenerateAsync(
        string systemPrompt, string userPrompt,
        float temperature = 0.7f, CancellationToken ct = default)
    {
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            try
            {
                var messages = new List<ChatMessage>
                {
                    new(ChatRole.System, systemPrompt),
                    new(ChatRole.User, userPrompt)
                };

                var options = new ChatOptions
                {
                    Temperature = temperature,
                    AdditionalProperties = new AdditionalPropertiesDictionary
                    {
                        ["num_ctx"] = _ollamaContextSize
                    }
                };
                var response = await _chatClient.GetResponseAsync(messages, options, ct);
                var text = response.Text;

                if (string.IsNullOrWhiteSpace(text))
                {
                    if (attempt < MaxRetries)
                    {
                        _logger.LogWarning("LLM returned empty response (attempt {Attempt}/{Max}), retrying...",
                            attempt + 1, MaxRetries + 1);
                        await Task.Delay(RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)], ct);
                        continue;
                    }
                    return Result.Fail("LLM returned empty response after retries");
                }

                _logger.LogDebug("LLM response length: {Length} (num_ctx={NumCtx})", text.Length, _ollamaContextSize);
                return Result.Ok(text);
            }
            catch (TaskCanceledException) when (ct.IsCancellationRequested)
            {
                return Result.Fail("LLM request was cancelled");
            }
            catch (Exception ex) when (attempt < MaxRetries)
            {
                _logger.LogWarning("LLM generation failed (attempt {Attempt}/{Max}): {Error}. Retrying in {Delay}ms...",
                    attempt + 1, MaxRetries + 1, ex.Message, RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)]);
                await Task.Delay(RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)], ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LLM generation failed after {MaxRetries} retries", MaxRetries + 1);
                return Result.Fail($"LLM error: {ex.Message}");
            }
        }

        return Result.Fail("LLM generation failed after retries");
    }

    public async Task<Result<T>> GenerateJsonAsync<T>(
        string systemPrompt, string userPrompt,
        float temperature = 0.3f, CancellationToken ct = default) where T : class
    {
        var jsonPrompt = systemPrompt + "\n\nIMPORTANT: Respond ONLY with valid JSON. No markdown, no explanations. Do NOT include any thinking or reasoning text.";
        var result = await GenerateAsync(jsonPrompt, userPrompt, temperature, ct);
        if (result.IsFailed) return result.ToResult<T>();

        try
        {
            var text = result.Value.Trim();

            // Strip <think>...</think> blocks (qwen3 thinking mode)
            text = Regex.Replace(text, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase).Trim();

            // Strip markdown code fences if present
            if (text.StartsWith("```")) 
            {
                var firstNewline = text.IndexOf('\n');
                var lastFence = text.LastIndexOf("```");
                if (firstNewline >= 0 && lastFence > firstNewline)
                    text = text[(firstNewline + 1)..lastFence].Trim();
            }

            // If text still doesn't start with { or [, try to find JSON in the response
            if (!text.StartsWith('{') && !text.StartsWith('['))
            {
                var jsonStart = text.IndexOf('{');
                if (jsonStart >= 0)
                {
                    var jsonEnd = text.LastIndexOf('}');
                    if (jsonEnd > jsonStart)
                        text = text[jsonStart..(jsonEnd + 1)];
                }
            }

            _logger.LogDebug("Parsing JSON response: {Text}", text.Length > 500 ? text[..500] : text);

            var obj = JsonSerializer.Deserialize<T>(text, _jsonOptions);

            return obj is null 
                ? Result.Fail<T>("JSON deserialized to null") 
                : Result.Ok(obj);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse JSON from LLM response: {Text}", result.Value);
            return Result.Fail<T>($"JSON parse error: {ex.Message}");
        }
    }

    public async Task<Result<string>> GenerateWithVisionAsync(
        string systemPrompt, string userPrompt, byte[] imageBytes,
        string mimeType = "image/jpeg", float temperature = 0.3f,
        CancellationToken ct = default)
    {
        // Use direct HTTP to Ollama API when available — bypasses OllamaSharp streaming issues
        // that cause "Done=true" stream corruption errors with vision models.
        // This approach matches the proven Igor/VIGOR pattern.
        if (!string.IsNullOrEmpty(_ollamaUrl) && !string.IsNullOrEmpty(_visionModel))
        {
            return await GenerateVisionDirectHttpAsync(systemPrompt, userPrompt, imageBytes, mimeType, temperature, ct);
        }

        // Fallback to Microsoft.Extensions.AI for non-Ollama providers
        var client = _visionClient ?? _chatClient;
        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, [
                    new TextContent(userPrompt),
                    new DataContent(imageBytes, mimeType)
                ])
            };

            var options = new ChatOptions
            {
                Temperature = temperature,
                AdditionalProperties = new AdditionalPropertiesDictionary
                {
                    ["num_ctx"] = _ollamaContextSize
                }
            };
            var response = await client.GetResponseAsync(messages, options, ct);
            var text = response.Text;

            if (string.IsNullOrWhiteSpace(text))
                return Result.Fail("Vision LLM returned empty response");

            return Result.Ok(text);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Vision LLM generation failed");
            return Result.Fail($"Vision LLM error: {ex.Message}");
        }
    }

    /// <summary>
    /// Direct HTTP POST to Ollama /api/chat with stream=false, think=false.
    /// Avoids OllamaSharp streaming corruption issues with vision models.
    /// </summary>
    private async Task<Result<string>> GenerateVisionDirectHttpAsync(
        string systemPrompt, string userPrompt, byte[] imageBytes,
        string mimeType, float temperature, CancellationToken ct)
    {
        var base64Image = Convert.ToBase64String(imageBytes);

        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            try
            {
                var requestBody = new
                {
                    model = _visionModel,
                    messages = new object[]
                    {
                        new { role = "system", content = systemPrompt },
                        new
                        {
                            role = "user",
                            content = userPrompt,
                            images = new[] { base64Image }
                        }
                    },
                    stream = false,
                    think = false,
                    keep_alive = "-1s",
                    options = new
                    {
                        temperature,
                        seed = 101,
                        num_ctx = _ollamaContextSize,
                        num_predict = 4096,       // Hard cap: OCR output should never need 4K+ tokens
                        repeat_penalty = 1.5f,     // Strongly penalize repetition patterns
                        repeat_last_n = 128,       // Look back 128 tokens for repetition
                        top_p = 0.9f               // Nucleus sampling to reduce low-probability hallucinations
                    }
                };

                var json = JsonSerializer.Serialize(requestBody);
                var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var url = $"{_ollamaUrl!.TrimEnd('/')}/api/chat";

                _logger.LogDebug("Vision direct HTTP to {Url} with model {Model} ({ImageSize} bytes)",
                    url, _visionModel, imageBytes.Length);

                var response = await _visionHttpClient.PostAsync(url, content, ct);
                response.EnsureSuccessStatusCode();

                var responseText = await response.Content.ReadAsStringAsync(ct);
                var responseJson = JsonSerializer.Deserialize<JsonElement>(responseText);

                // Try standard /api/chat response format
                string? result = null;
                if (responseJson.TryGetProperty("message", out var message) &&
                    message.TryGetProperty("content", out var msgContent))
                {
                    result = msgContent.GetString();
                }

                // Fallback: try thinking field (qwen3 sometimes puts content there)
                if (string.IsNullOrWhiteSpace(result) &&
                    responseJson.TryGetProperty("message", out var msg2) &&
                    msg2.TryGetProperty("thinking", out var thinking))
                {
                    result = thinking.GetString();
                }

                // Fallback: /api/generate format
                if (string.IsNullOrWhiteSpace(result) &&
                    responseJson.TryGetProperty("response", out var genResponse))
                {
                    result = genResponse.GetString();
                }

                if (string.IsNullOrWhiteSpace(result))
                    return Result.Fail("Vision LLM returned empty response");

                // Strip <think>...</think> blocks
                result = Regex.Replace(result, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase).Trim();

                // Detect and truncate hallucinated repetition loops.
                // Vision models (especially small ones like qwen3-vl:2b) can enter
                // repetition loops producing thousands of duplicate lines.
                result = TruncateRepetition(result);

                _logger.LogDebug("Vision direct HTTP response: {Length} chars", result.Length);
                return Result.Ok(result);
            }
            catch (TaskCanceledException) when (ct.IsCancellationRequested)
            {
                return Result.Fail("Vision LLM request was cancelled");
            }
            catch (Exception ex) when (attempt < MaxRetries)
            {
                _logger.LogWarning("Vision direct HTTP error (attempt {Attempt}/{Max}): {Error}. Retrying in {Delay}ms...",
                    attempt + 1, MaxRetries + 1, ex.Message, RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)]);
                await Task.Delay(RetryDelaysMs[Math.Min(attempt, RetryDelaysMs.Length - 1)], ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Vision direct HTTP failed after {MaxRetries} retries", MaxRetries + 1);
                return Result.Fail($"Vision LLM error: {ex.Message}");
            }
        }

        return Result.Fail("Vision LLM failed after retries");
    }

    /// <summary>
    /// Detects and truncates hallucinated repetition in LLM output.
    /// Small vision models can enter loops producing thousands of duplicate lines
    /// (e.g., "- Document Type: Fatura (Invoice)\n- Document Number: 163390" repeated 500x).
    /// This preserves the first occurrence(s) and cuts the rest.
    /// </summary>
    internal static string TruncateRepetition(string text, int maxConsecutiveRepeats = 3)
    {
        if (string.IsNullOrEmpty(text)) return text;
        if (text.Length < 500) return text;

        var lines = text.Split('\n');
        var sb = new System.Text.StringBuilder();
        int i = 0;

        while (i < lines.Length)
        {
            bool patternFound = false;

            // Try pattern periods 1, 2, 3 (single line, two-line block, three-line block)
            for (int period = 1; period <= 3 && !patternFound; period++)
            {
                if (i + period >= lines.Length) continue;

                // Count how many times the block of 'period' lines repeats consecutively
                int reps = 1;
                int checkStart = i + period;
                while (checkStart + period <= lines.Length)
                {
                    bool matches = true;
                    for (int j = 0; j < period; j++)
                    {
                        if (lines[i + j].Trim() != lines[checkStart + j].Trim())
                        { matches = false; break; }
                    }
                    if (!matches) break;
                    reps++;
                    checkStart += period;
                }

                if (reps > maxConsecutiveRepeats)
                {
                    // Keep first maxConsecutiveRepeats occurrences
                    for (int r = 0; r < maxConsecutiveRepeats; r++)
                        for (int j = 0; j < period; j++)
                            sb.AppendLine(lines[i + r * period + j]);
                    sb.AppendLine("[... repetitive content truncated ...]");
                    i = checkStart; // Skip past all repetitions
                    patternFound = true;
                }
            }

            if (!patternFound)
            {
                sb.AppendLine(lines[i]);
                i++;
            }
        }

        return sb.ToString().TrimEnd();
    }
}
