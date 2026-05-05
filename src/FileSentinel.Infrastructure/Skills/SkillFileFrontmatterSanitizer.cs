namespace FileSentinel.Infrastructure.Skills;

public static class SkillFileFrontmatterSanitizer
{
    public static string Sanitize(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return string.Empty;

        var trimmedContent = content.Trim();
        if (!trimmedContent.StartsWith("---", StringComparison.Ordinal))
            return trimmedContent;

        var endMarker = trimmedContent.IndexOf("---", 3, StringComparison.Ordinal);
        if (endMarker < 0)
            return trimmedContent;

        var yaml = trimmedContent[3..endMarker].Trim();
        var body = trimmedContent[(endMarker + 3)..].Trim();

        var allowedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "name",
            "description",
            "documenttypes",
            "version"
        };

        var cleanedLines = new List<string>();
        var insideAllowedList = false;

        foreach (var line in yaml.Split('\n'))
        {
            var trimmedLine = line.TrimStart();

            if (trimmedLine.StartsWith("- ") && insideAllowedList)
            {
                cleanedLines.Add(line);
                continue;
            }

            var colonIndex = trimmedLine.IndexOf(':');
            if (colonIndex > 0 && !trimmedLine.StartsWith('-'))
            {
                var key = trimmedLine[..colonIndex].Trim();
                insideAllowedList = allowedKeys.Contains(key);
                if (insideAllowedList)
                    cleanedLines.Add(line);

                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmedLine))
                cleanedLines.Add(line);
        }

        var cleanYaml = string.Join("\n", cleanedLines).Trim();
        return string.IsNullOrWhiteSpace(body)
            ? $"---\n{cleanYaml}\n---\n"
            : $"---\n{cleanYaml}\n---\n\n{body}\n";
    }
}