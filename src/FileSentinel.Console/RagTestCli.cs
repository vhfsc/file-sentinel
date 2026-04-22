using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Queries;
using FileSentinel.Infrastructure.Rag;

namespace FileSentinel.Console;

/// <summary>
/// Interactive CLI for testing RAG queries against real data.
/// Usage: dotnet run -- --test-rag
///        dotnet run -- --test-rag --query "@file:FAQ.pdf quem pode assinar?"
/// </summary>
public class RagTestCli
{
    private readonly IServiceProvider _services;
    private readonly ILogger<RagTestCli> _logger;

    public RagTestCli(IServiceProvider services)
    {
        _services = services;
        _logger = services.GetRequiredService<ILogger<RagTestCli>>();
    }

    public async Task RunAsync(string? singleQuery = null)
    {
        System.Console.OutputEncoding = System.Text.Encoding.UTF8;
        System.Console.WriteLine("╔══════════════════════════════════════╗");
        System.Console.WriteLine("║    File Sentinel — RAG Test CLI     ║");
        System.Console.WriteLine("╚══════════════════════════════════════╝");
        System.Console.WriteLine();

        if (!string.IsNullOrEmpty(singleQuery))
        {
            await ExecuteQueryAsync(singleQuery, []);
            return;
        }

        System.Console.WriteLine("Commands:");
        System.Console.WriteLine("  Type a query to test RAG (e.g., @file:invoice.pdf what is the total?)");
        System.Console.WriteLine("  /files           — List all processed files");
        System.Console.WriteLine("  /file <name>     — Show file details");
        System.Console.WriteLine("  /vectors <name>  — Show vector chunks for a file");
        System.Console.WriteLine("  /clear           — Clear conversation history");
        System.Console.WriteLine("  /quit            — Exit");
        System.Console.WriteLine();

        var history = new List<(string Role, string Text)>();

        while (true)
        {
            System.Console.ForegroundColor = ConsoleColor.Cyan;
            System.Console.Write("You: ");
            System.Console.ResetColor();

            var input = System.Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(input)) continue;

            if (input.Equals("/quit", StringComparison.OrdinalIgnoreCase) ||
                input.Equals("/exit", StringComparison.OrdinalIgnoreCase))
                break;

            if (input.Equals("/clear", StringComparison.OrdinalIgnoreCase))
            {
                history.Clear();
                System.Console.WriteLine("  [Conversation cleared]");
                System.Console.WriteLine();
                continue;
            }

            if (input.Equals("/files", StringComparison.OrdinalIgnoreCase))
            {
                await ListFilesAsync();
                continue;
            }

            if (input.StartsWith("/file ", StringComparison.OrdinalIgnoreCase))
            {
                await ShowFileDetailsAsync(input[6..].Trim());
                continue;
            }

            if (input.StartsWith("/vectors ", StringComparison.OrdinalIgnoreCase))
            {
                await ShowVectorChunksAsync(input[9..].Trim());
                continue;
            }

            await ExecuteQueryAsync(input, history);
        }

        System.Console.WriteLine("Goodbye!");
    }

    private async Task ExecuteQueryAsync(string query, List<(string Role, string Text)> history)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        using var scope = _services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<RagQueryHandler>();

        // Parse directives for display
        var (cleanQuery, targetFiles, targetTags) = RagQueryHandler.ParseQueryDirectives(query);

        if (targetFiles.Count > 0)
        {
            System.Console.ForegroundColor = ConsoleColor.DarkYellow;
            System.Console.WriteLine($"  [Targeting files: {string.Join(", ", targetFiles)}]");
            System.Console.ResetColor();
        }
        if (targetTags.Count > 0)
        {
            System.Console.ForegroundColor = ConsoleColor.DarkYellow;
            System.Console.WriteLine($"  [Targeting tags: {string.Join(", ", targetTags)}]");
            System.Console.ResetColor();
        }

        var result = await handler.QueryAsync(query, history);

        sw.Stop();

        if (result.IsFailed)
        {
            System.Console.ForegroundColor = ConsoleColor.Red;
            System.Console.WriteLine($"  Error: {string.Join("; ", result.Errors.Select(e => e.Message))}");
            System.Console.ResetColor();
            System.Console.WriteLine();
            return;
        }

        var response = result.Value;

        // Display answer
        System.Console.ForegroundColor = ConsoleColor.Green;
        System.Console.Write("Assistant: ");
        System.Console.ResetColor();
        System.Console.WriteLine(response.Answer);

        // Display metadata
        System.Console.ForegroundColor = ConsoleColor.DarkGray;
        System.Console.WriteLine($"  [{response.QueryType} | {response.SourceCount} sources | {sw.ElapsedMilliseconds}ms]");
        if (response.SourceFiles?.Count > 0)
        {
            System.Console.WriteLine($"  [Files: {string.Join(", ", response.SourceFiles)}]");
        }
        System.Console.ResetColor();
        System.Console.WriteLine();

        // Update history
        history.Add(("user", query));
        history.Add(("assistant", response.Answer));
    }

    private async Task ListFilesAsync()
    {
        using var scope = _services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
        var files = await repo.GetRecentAsync(100);

        System.Console.WriteLine();
        System.Console.ForegroundColor = ConsoleColor.Yellow;
        System.Console.WriteLine($"  {"#",-4} {"Type",-15} {"FileName",-50} {"Tags",-5} {"Size",10}");
        System.Console.WriteLine($"  {"─",-4} {"─",-15} {"─",-50} {"─",-5} {"─",10}");
        System.Console.ResetColor();

        var idx = 1;
        foreach (var f in files)
        {
            var size = f.FileSizeBytes > 1024 * 1024
                ? $"{f.FileSizeBytes / (1024.0 * 1024):F1} MB"
                : $"{f.FileSizeBytes / 1024.0:F0} KB";
            var name = f.OriginalFileName.Length > 48
                ? f.OriginalFileName[..45] + "..."
                : f.OriginalFileName;

            System.Console.WriteLine($"  {idx,-4} {f.DocumentType,-15} {name,-50} {f.Tags.Count,-5} {size,10}");
            idx++;
        }

        System.Console.WriteLine($"  Total: {files.Count} files");
        System.Console.WriteLine();
    }

    private async Task ShowFileDetailsAsync(string nameQuery)
    {
        using var scope = _services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
        var matches = await repo.FindByFileNameAsync(nameQuery);

        if (matches.Count == 0)
        {
            System.Console.WriteLine($"  No file found matching '{nameQuery}'");
            System.Console.WriteLine();
            return;
        }

        foreach (var f in matches.Take(3))
        {
            System.Console.WriteLine();
            System.Console.ForegroundColor = ConsoleColor.Yellow;
            System.Console.WriteLine($"  ═══ {f.OriginalFileName} ═══");
            System.Console.ResetColor();
            System.Console.WriteLine($"  ID:            {f.Id}");
            System.Console.WriteLine($"  Type:          {f.DocumentType}");
            System.Console.WriteLine($"  Category:      {f.FileCategory}");
            System.Console.WriteLine($"  Tags:          {string.Join(", ", f.Tags.Select(t => t.Name))}");
            System.Console.WriteLine($"  Confidence:    {f.ClassificationConfidence:P0}");
            System.Console.WriteLine($"  Processed:     {f.ProcessedAt:yyyy-MM-dd HH:mm}");
            System.Console.WriteLine($"  IsDuplicate:   {f.IsDuplicate}");
            System.Console.WriteLine($"  Summary:       {Truncate(f.Summary, 200)}");
            System.Console.WriteLine($"  Extraction:    {f.FullExtraction.Length} chars");
            System.Console.WriteLine($"  Structured:    {Truncate(f.StructuredDataJson, 300)}");
            System.Console.WriteLine();
        }
    }

    private async Task ShowVectorChunksAsync(string nameQuery)
    {
        using var scope = _services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IProcessedFileRepository>();
        var vectorStore = _services.GetRequiredService<Application.Interfaces.IVectorStore>();

        var matches = await repo.FindByFileNameAsync(nameQuery);
        if (matches.Count == 0)
        {
            System.Console.WriteLine($"  No file found matching '{nameQuery}'");
            return;
        }

        var file = matches[0];
        System.Console.WriteLine();
        System.Console.ForegroundColor = ConsoleColor.Yellow;
        System.Console.WriteLine($"  Vector chunks for: {file.OriginalFileName}");
        System.Console.ResetColor();

        // Generate a dummy embedding to search — use the file's own content summary
        var embeddingService = _services.GetRequiredService<Application.Interfaces.IEmbeddingService>();
        var embResult = await embeddingService.GenerateEmbeddingAsync(file.Summary);

        if (embResult.IsFailed)
        {
            System.Console.WriteLine($"  Failed to generate embedding: {string.Join("; ", embResult.Errors.Select(e => e.Message))}");
            return;
        }

        var results = await vectorStore.SimilaritySearchAsync(embResult.Value, limit: 50, minScore: 0.0);
        var fileChunks = results
            .Where(r => r.Metadata.TryGetValue("fileId", out var fid) &&
                        fid == file.Id.ToString())
            .OrderBy(r => r.Metadata.TryGetValue("chunkIndex", out var ci) ? int.Parse(ci) : 0)
            .ToList();

        if (fileChunks.Count == 0)
        {
            System.Console.WriteLine("  No vector chunks found for this file.");
            System.Console.WriteLine();
            return;
        }

        foreach (var chunk in fileChunks)
        {
            var idx = chunk.Metadata.TryGetValue("chunkIndex", out var ci) ? ci : "?";
            var total = chunk.Metadata.TryGetValue("totalChunks", out var tc) ? tc : "?";
            System.Console.ForegroundColor = ConsoleColor.DarkCyan;
            System.Console.Write($"  Chunk {idx}/{total}");
            System.Console.ForegroundColor = ConsoleColor.DarkGray;
            System.Console.WriteLine($"  (score: {chunk.Score:F4}, {chunk.Content.Length} chars)");
            System.Console.ResetColor();
            System.Console.WriteLine($"    {Truncate(chunk.Content, 150)}");
            System.Console.WriteLine();
        }

        System.Console.WriteLine($"  Total chunks: {fileChunks.Count}");
        System.Console.WriteLine();
    }

    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return "(empty)";
        var clean = text.ReplaceLineEndings(" ");
        return clean.Length <= maxLength ? clean : clean[..(maxLength - 3)] + "...";
    }
}
