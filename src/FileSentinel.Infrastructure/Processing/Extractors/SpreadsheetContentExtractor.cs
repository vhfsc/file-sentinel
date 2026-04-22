using System.Text;
using FluentResults;
using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace FileSentinel.Infrastructure.Processing.Extractors;

public class SpreadsheetContentExtractor : IContentExtractor
{
    private readonly ILogger<SpreadsheetContentExtractor> _logger;

    public SpreadsheetContentExtractor(ILogger<SpreadsheetContentExtractor> logger)
    {
        _logger = logger;
    }

    public FileCategory SupportedCategory => FileCategory.Spreadsheet;

    public Task<Result<string>> ExtractAsync(string filePath, CancellationToken ct = default)
    {
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();

            var text = ext switch
            {
                ".xlsx" => ExtractXlsx(filePath),
                ".xls" => $"[Legacy .xls format - file: {Path.GetFileName(filePath)}, size: {new FileInfo(filePath).Length / 1024.0:F1} KB]",
                _ => $"[Unsupported spreadsheet format: {ext}]"
            };

            if (string.IsNullOrWhiteSpace(text))
                text = "[Empty spreadsheet - no extractable content]";

            _logger.LogInformation("Extracted {Length} chars from spreadsheet {File}",
                text.Length, Path.GetFileName(filePath));

            return Task.FromResult(Result.Ok(text));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Spreadsheet extraction failed for {File}", filePath);
            return Task.FromResult(Result.Fail<string>($"Spreadsheet extraction failed: {ex.Message}"));
        }
    }

    private string ExtractXlsx(string filePath)
    {
        using var doc = SpreadsheetDocument.Open(filePath, false);
        var workbookPart = doc.WorkbookPart;
        if (workbookPart?.Workbook?.Sheets is null)
            return "[Empty spreadsheet]";

        var sb = new StringBuilder();
        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;

        var sheets = workbookPart.Workbook.Sheets!.Elements<Sheet>().ToList();
        var maxRows = 200; // Limit rows per sheet to keep content manageable

        foreach (var sheet in sheets)
        {
            var sheetName = sheet.Name?.Value ?? "Sheet";
            sb.AppendLine($"=== Sheet: {sheetName} ===");

            if (sheet.Id?.Value is null) continue;

            var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id.Value);
            var sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>();
            if (sheetData is null) continue;

            var rowCount = 0;
            foreach (var row in sheetData.Elements<Row>())
            {
                if (rowCount >= maxRows)
                {
                    sb.AppendLine($"[... truncated after {maxRows} rows ...]");
                    break;
                }

                var cells = row.Elements<Cell>().ToList();
                var cellValues = cells.Select(c => GetCellValue(c, sharedStrings)).ToList();

                // Skip completely empty rows
                if (cellValues.All(string.IsNullOrWhiteSpace)) continue;

                sb.AppendLine("| " + string.Join(" | ", cellValues) + " |");
                rowCount++;
            }

            sb.AppendLine();
        }

        return sb.ToString().Trim();
    }

    private static string GetCellValue(Cell cell, SharedStringTable? sharedStrings)
    {
        var value = cell.CellValue?.Text ?? "";

        if (cell.DataType?.Value == CellValues.SharedString
            && sharedStrings is not null
            && int.TryParse(value, out var index))
        {
            var items = sharedStrings.Elements<SharedStringItem>().ToList();
            if (index < items.Count)
                return items[index].InnerText;
        }

        return value;
    }
}
