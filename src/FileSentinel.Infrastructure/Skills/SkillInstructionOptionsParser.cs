using System.Text.RegularExpressions;

namespace FileSentinel.Infrastructure.Skills;

public enum StructuredVisionMode
{
    Off,
    Prefer,
    Force
}

public sealed record SkillInstructionOptions(
    StructuredVisionMode StructuredVisionMode = StructuredVisionMode.Off,
    bool LayoutSensitive = false);

public sealed record ParsedSkillInstructions(
    string Instructions,
    SkillInstructionOptions Options);

public static class SkillInstructionOptionsParser
{
    private static readonly Regex OptionsSectionRegex = new(
        @"(?ms)^##\s*File Sentinel Options\s*$\r?\n(?<body>.*?)(?=^##\s+|\z)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex FirstSectionHeadingRegex = new(
        @"(?m)^##\s+",
        RegexOptions.Compiled);

    public static ParsedSkillInstructions Parse(string? rawInstructions)
    {
        if (string.IsNullOrWhiteSpace(rawInstructions))
            return new ParsedSkillInstructions(string.Empty, new SkillInstructionOptions());

        var options = new SkillInstructionOptions();
        var sanitized = rawInstructions.Trim();
        var match = OptionsSectionRegex.Match(sanitized);
        if (!match.Success)
            return new ParsedSkillInstructions(sanitized, options);

        options = ParseOptions(match.Groups["body"].Value);
        sanitized = OptionsSectionRegex.Replace(sanitized, string.Empty).Trim();
        sanitized = Regex.Replace(sanitized, @"\n{3,}", "\n\n");

        return new ParsedSkillInstructions(sanitized, options);
    }

    public static SkillInstructionOptions ParseOptionsFromSkillFile(string? rawSkillFileContent)
    {
        var body = ExtractBody(rawSkillFileContent);
        return Parse(body).Options;
    }

    public static string ApplyOptionsToSkillFile(string? rawSkillFileContent, SkillInstructionOptions options)
    {
        if (string.IsNullOrWhiteSpace(rawSkillFileContent))
            return BuildOptionsSection(options);

        if (!TrySplitSkillFile(rawSkillFileContent, out var header, out var body))
            return ApplyOptionsToInstructions(rawSkillFileContent, options);

        var updatedBody = ApplyOptionsToInstructions(body, options);
        return string.IsNullOrWhiteSpace(updatedBody)
            ? header.TrimEnd() + "\n"
            : $"{header.TrimEnd()}\n\n{updatedBody.TrimEnd()}\n";
    }

    private static SkillInstructionOptions ParseOptions(string body)
    {
        var structuredVisionMode = StructuredVisionMode.Off;
        var layoutSensitive = false;

        foreach (var rawLine in body.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            line = line.TrimStart('-', '*').Trim();
            var separatorIndex = line.IndexOf(':');
            if (separatorIndex <= 0)
                continue;

            var key = NormalizeKey(line[..separatorIndex]);
            var value = line[(separatorIndex + 1)..].Trim();

            if (key is "structuredvision" or "enablestructuredvision" or "structuredvisionmode")
                structuredVisionMode = ParseStructuredVisionMode(value);
            else if (key is "layoutsensitive" or "preservelayout")
                layoutSensitive = IsTruthy(value);
        }

        return new SkillInstructionOptions(structuredVisionMode, layoutSensitive);
    }

    private static string NormalizeKey(string key)
        => key.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();

    public static string FormatStructuredVisionMode(StructuredVisionMode mode)
        => mode switch
        {
            StructuredVisionMode.Prefer => "prefer",
            StructuredVisionMode.Force => "force",
            _ => "off"
        };

    private static bool IsTruthy(string value)
        => value.Equals("true", StringComparison.OrdinalIgnoreCase)
           || value.Equals("yes", StringComparison.OrdinalIgnoreCase)
           || value.Equals("on", StringComparison.OrdinalIgnoreCase)
           || value.Equals("1", StringComparison.OrdinalIgnoreCase);

    private static StructuredVisionMode ParseStructuredVisionMode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return StructuredVisionMode.Off;

        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "true" or "yes" or "on" or "1" => StructuredVisionMode.Prefer,
            "false" or "no" or "0" or "off" => StructuredVisionMode.Off,
            "prefer" => StructuredVisionMode.Prefer,
            "force" => StructuredVisionMode.Force,
            _ => StructuredVisionMode.Off
        };
    }

    private static string ApplyOptionsToInstructions(string? rawInstructions, SkillInstructionOptions options)
    {
        var parsed = Parse(rawInstructions);
        var cleanedInstructions = parsed.Instructions.Trim();
        var optionsSection = BuildOptionsSection(options);

        if (string.IsNullOrWhiteSpace(cleanedInstructions))
            return optionsSection;

        var firstSectionMatch = FirstSectionHeadingRegex.Match(cleanedInstructions);
        if (!firstSectionMatch.Success)
            return $"{cleanedInstructions}\n\n{optionsSection}";

        var beforeSections = cleanedInstructions[..firstSectionMatch.Index].TrimEnd();
        var fromFirstSection = cleanedInstructions[firstSectionMatch.Index..].TrimStart();

        return string.IsNullOrWhiteSpace(beforeSections)
            ? $"{optionsSection}\n\n{fromFirstSection}"
            : $"{beforeSections}\n\n{optionsSection}\n\n{fromFirstSection}";
    }

    private static string BuildOptionsSection(SkillInstructionOptions options)
    {
        var lines = new List<string>
        {
            "## File Sentinel Options",
            $"- structured-vision: {FormatStructuredVisionMode(options.StructuredVisionMode)}"
        };

        if (options.LayoutSensitive)
            lines.Add("- layout-sensitive: true");

        return string.Join("\n", lines);
    }

    private static string ExtractBody(string? rawSkillFileContent)
    {
        if (!TrySplitSkillFile(rawSkillFileContent, out _, out var body))
            return rawSkillFileContent?.Trim() ?? string.Empty;

        return body;
    }

    private static bool TrySplitSkillFile(string? rawSkillFileContent, out string header, out string body)
    {
        header = string.Empty;
        body = string.Empty;

        if (string.IsNullOrWhiteSpace(rawSkillFileContent))
            return false;

        var trimmed = rawSkillFileContent.Trim();
        if (!trimmed.StartsWith("---", StringComparison.Ordinal))
            return false;

        var endMarker = trimmed.IndexOf("---", 3, StringComparison.Ordinal);
        if (endMarker < 0)
            return false;

        header = trimmed[..(endMarker + 3)];
        body = trimmed[(endMarker + 3)..].Trim();
        return true;
    }
}