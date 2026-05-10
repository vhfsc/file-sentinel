namespace FileSentinel.Console.Views;

internal static class ChatFocusState
{
    public static string BuildEffectiveQuery(
        string rawQuery,
        IReadOnlyList<string> explicitFiles,
        IReadOnlyList<string> explicitTags,
        IReadOnlyList<string> frozenFiles,
        IReadOnlyList<string> frozenTags)
    {
        if (explicitFiles.Count > 0 || explicitTags.Count > 0)
            return rawQuery;

        if (frozenFiles.Count == 0 && frozenTags.Count == 0)
            return rawQuery;

        var frozenDirectives = new List<string>();
        frozenDirectives.AddRange(frozenFiles.Select(file => $"@file:{FormatFileDirective(file)}"));
        frozenDirectives.AddRange(frozenTags.Select(tag => $"#{tag}"));

        return $"{string.Join(" ", frozenDirectives)} {rawQuery}".Trim();
    }

    public static string GetFocusLabel(
        IReadOnlyList<string> frozenFiles,
        IReadOnlyList<string> frozenTags,
        IReadOnlyList<string> recentContextFiles)
    {
        if (frozenFiles.Count > 0 || frozenTags.Count > 0)
            return $"Focus: {FormatTargetSummary(frozenFiles, frozenTags)} (frozen for this chat)";

        if (recentContextFiles.Count > 0)
            return $"Recent context: {FormatItemList(recentContextFiles)}";

        return "Focus: generic search (no frozen files or tags)";
    }

    public static string FormatTargetSummary(IEnumerable<string> files, IEnumerable<string> tags)
    {
        var parts = new List<string>();
        var fileList = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        var tagList = tags.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();

        if (fileList.Count > 0)
            parts.Add($"files {FormatItemList(fileList)}");
        if (tagList.Count > 0)
            parts.Add($"tags {FormatItemList(tagList.Select(tag => $"#{tag}").ToList())}");

        return parts.Count == 0 ? "none" : string.Join(" + ", parts);
    }

    public static string FormatItemList(IReadOnlyList<string> items, int maxVisible = 3)
    {
        if (items.Count == 0)
            return "none";

        var visible = items.Take(maxVisible).ToList();
        return items.Count > maxVisible
            ? $"{string.Join(", ", visible)}, +{items.Count - maxVisible} more"
            : string.Join(", ", visible);
    }

    public static string FormatFileDirective(string fileName)
        => fileName.Contains(' ') ? $"\"{fileName}\"" : fileName;
}