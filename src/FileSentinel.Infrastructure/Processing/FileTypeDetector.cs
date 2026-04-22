using System.IO.Compression;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Processing;

public class FileTypeDetector : IFileTypeDetector
{
    private static readonly Dictionary<string, (FileCategory Category, string MimeType)> ExtensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        { ".pdf", (FileCategory.Pdf, "application/pdf") },
        { ".jpg", (FileCategory.Image, "image/jpeg") },
        { ".jpeg", (FileCategory.Image, "image/jpeg") },
        { ".png", (FileCategory.Image, "image/png") },
        { ".gif", (FileCategory.Image, "image/gif") },
        { ".bmp", (FileCategory.Image, "image/bmp") },
        { ".webp", (FileCategory.Image, "image/webp") },
        { ".tiff", (FileCategory.Image, "image/tiff") },
        { ".tif", (FileCategory.Image, "image/tiff") },
        { ".txt", (FileCategory.Text, "text/plain") },
        { ".md", (FileCategory.Text, "text/markdown") },
        { ".csv", (FileCategory.Text, "text/csv") },
        { ".json", (FileCategory.Text, "application/json") },
        { ".xml", (FileCategory.Text, "application/xml") },
        { ".html", (FileCategory.Text, "text/html") },
        { ".log", (FileCategory.Text, "text/plain") },
        { ".cs", (FileCategory.Text, "text/x-csharp") },
        { ".js", (FileCategory.Text, "text/javascript") },
        { ".ts", (FileCategory.Text, "text/typescript") },
        { ".py", (FileCategory.Text, "text/x-python") },
        { ".java", (FileCategory.Text, "text/x-java") },
        { ".cpp", (FileCategory.Text, "text/x-c++src") },
        { ".c", (FileCategory.Text, "text/x-csrc") },
        { ".h", (FileCategory.Text, "text/x-chdr") },
        { ".yaml", (FileCategory.Text, "text/yaml") },
        { ".yml", (FileCategory.Text, "text/yaml") },
        { ".docx", (FileCategory.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document") },
        { ".xlsx", (FileCategory.Spreadsheet, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet") },
        { ".xls", (FileCategory.Spreadsheet, "application/vnd.ms-excel") },
    };

    public Task<(FileCategory Category, string MimeType)> DetectAsync(string filePath, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(filePath);
        if (ExtensionMap.TryGetValue(ext, out var result))
            return Task.FromResult(result);

        // Fallback: try to detect by magic bytes
        return Task.FromResult(DetectByContent(filePath));
    }

    private static (FileCategory, string) DetectByContent(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            var header = new byte[8];
            var read = fs.Read(header, 0, header.Length);
            if (read < 4) return (FileCategory.Unknown, "application/octet-stream");

            // PDF: %PDF
            if (header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46)
                return (FileCategory.Pdf, "application/pdf");

            // PNG: 89 50 4E 47
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
                return (FileCategory.Image, "image/png");

            // JPEG: FF D8 FF
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
                return (FileCategory.Image, "image/jpeg");

            // DOCX / XLSX / ZIP: PK (50 4B) — distinguish by inspecting ZIP entries
            if (header[0] == 0x50 && header[1] == 0x4B)
                return DetectOpenXmlType(filePath);

            return (FileCategory.Text, "text/plain");
        }
        catch
        {
            return (FileCategory.Unknown, "application/octet-stream");
        }
    }

    private static (FileCategory, string) DetectOpenXmlType(string filePath)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(filePath);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    return (FileCategory.Spreadsheet, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
                if (entry.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase))
                    return (FileCategory.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
            }
            // Default ZIP → treat as unknown
            return (FileCategory.Unknown, "application/zip");
        }
        catch
        {
            return (FileCategory.Unknown, "application/octet-stream");
        }
    }
}
