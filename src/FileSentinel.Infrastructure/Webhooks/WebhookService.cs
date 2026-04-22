using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FileSentinel.Application.Configuration;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Webhooks;

public class WebhookService : IAsyncDisposable
{
    private readonly HttpClient _httpClient;
    private readonly WebhookOptions _options;
    private readonly ILogger<WebhookService> _logger;

    public WebhookService(IOptions<WebhookOptions> options, ILogger<WebhookService> logger)
    {
        _options = options.Value;
        _logger = logger;
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task NotifyFileProcessedAsync(ProcessedFile file, CancellationToken ct = default)
    {
        if (!_options.Enabled || _options.Endpoints.Count == 0)
            return;

        var payload = BuildPayload(file);

        foreach (var endpoint in _options.Endpoints)
        {
            if (!endpoint.Enabled) continue;

            // Filter by event type
            if (endpoint.Events.Count > 0 && !endpoint.Events.Contains("file.processed"))
                continue;

            // Filter by document type
            if (endpoint.DocumentTypeFilter.Count > 0 &&
                !endpoint.DocumentTypeFilter.Any(t => t.Equals(file.DocumentType, StringComparison.OrdinalIgnoreCase)))
                continue;

            await SendWebhookAsync(endpoint, payload, ct);
        }
    }

    public async Task NotifyFileFailedAsync(string filePath, string error, CancellationToken ct = default)
    {
        if (!_options.Enabled || _options.Endpoints.Count == 0)
            return;

        var payload = new
        {
            @event = "file.failed",
            timestamp = DateTime.UtcNow,
            data = new
            {
                filePath,
                fileName = Path.GetFileName(filePath),
                error
            }
        };

        foreach (var endpoint in _options.Endpoints)
        {
            if (!endpoint.Enabled) continue;
            if (endpoint.Events.Count > 0 && !endpoint.Events.Contains("file.failed"))
                continue;

            await SendWebhookAsync(endpoint, payload, ct);
        }
    }

    private static object BuildPayload(ProcessedFile file)
    {
        return new
        {
            @event = "file.processed",
            timestamp = DateTime.UtcNow,
            data = new
            {
                id = file.Id,
                fileName = file.OriginalFileName,
                documentType = file.DocumentType,
                category = file.FileCategory.ToString(),
                confidence = file.ClassificationConfidence,
                summary = file.Summary,
                tags = file.Tags.Select(t => t.Name).ToList(),
                primaryTag = file.PrimaryTag,
                structuredData = file.StructuredDataJson,
                fileSizeBytes = file.FileSizeBytes,
                storedPath = file.StoredFilePath,
                processedAt = file.ProcessedAt,
                processingDuration = file.ProcessingDuration?.TotalSeconds
            }
        };
    }

    private async Task SendWebhookAsync(WebhookEndpoint endpoint, object payload, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Url);
            request.Content = JsonContent.Create(payload, options: new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = false
            });

            // Add custom headers
            foreach (var header in endpoint.Headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            // Add auth header if configured
            if (!string.IsNullOrEmpty(endpoint.AuthToken))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer", endpoint.AuthToken);
            }

            var response = await _httpClient.SendAsync(request, ct);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Webhook sent to {Url} — {Status}",
                    endpoint.Url, response.StatusCode);
            }
            else
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Webhook to {Url} returned {Status}: {Body}",
                    endpoint.Url, response.StatusCode, body.Length > 200 ? body[..200] : body);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Webhook failed for {Url}", endpoint.Url);
        }
    }

    public ValueTask DisposeAsync()
    {
        _httpClient.Dispose();
        return ValueTask.CompletedTask;
    }
}
