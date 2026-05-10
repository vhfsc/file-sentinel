using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FileSentinel.Infrastructure.Skills;

public sealed record SkillFieldContract(
    string Name,
    bool Required,
    bool IsArray,
    IReadOnlyList<SkillFieldContract> Children)
{
    public bool HasChildren => Children.Count > 0;
}

public sealed record SkillExtractionContract(
    IReadOnlyList<SkillFieldContract> RequiredFields,
    IReadOnlyList<SkillFieldContract> OptionalFields,
    JsonNode? ExampleJson,
    IReadOnlyList<string> ValidationRules)
{
    public bool HasSchema => RequiredFields.Count > 0 || OptionalFields.Count > 0 || ExampleJson is not null;
}

public static class SkillExtractionContractParser
{
    private static readonly Regex SectionRegex = new(
        @"(?ims)^##\s*(?<name>[^\r\n]+)\s*$\r?\n(?<body>.*?)(?=^##\s+|\z)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex FieldLineRegex = new(
        @"^(?<indent>\s*)[-*]\s+\*\*(?<name>[^*]+)\*\*(?<rest>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex JsonBlockRegex = new(
        @"```json\s*(?<json>[\s\S]*?)```",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BacktickNameRegex = new(
        @"`(?<name>[^`]+)`",
        RegexOptions.Compiled);

    private static readonly Regex JsonFieldNameRegex = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.Compiled);

    public static SkillExtractionContract Parse(string? skillInstructions)
    {
        if (string.IsNullOrWhiteSpace(skillInstructions))
        {
            return new SkillExtractionContract([], [], null, []);
        }

        var requiredBuilders = ParseFieldSection(ExtractSection(skillInstructions, "Required Fields"), required: true);
        var optionalBuilders = ParseFieldSection(ExtractSection(skillInstructions, "Optional Fields"), required: false);
        var validationLines = ExtractBulletLines(ExtractSection(skillInstructions, "Validation"));
        var exampleJson = ExtractExampleJson(skillInstructions);

        MergeExampleFields(exampleJson, requiredBuilders, optionalBuilders);
        ApplyValidationHints(validationLines, requiredBuilders, optionalBuilders);

        return new SkillExtractionContract(
            requiredBuilders.Select(builder => builder.Build()).ToList(),
            optionalBuilders.Select(builder => builder.Build()).ToList(),
            exampleJson,
            validationLines);
    }

    private static string? ExtractSection(string skillInstructions, string sectionName)
    {
        foreach (Match match in SectionRegex.Matches(skillInstructions))
        {
            if (string.Equals(match.Groups["name"].Value.Trim(), sectionName, StringComparison.OrdinalIgnoreCase))
                return match.Groups["body"].Value.Trim();
        }

        return null;
    }

    private static List<FieldBuilder> ParseFieldSection(string? sectionBody, bool required)
    {
        var roots = new List<FieldBuilder>();
        if (string.IsNullOrWhiteSpace(sectionBody))
            return roots;

        var stack = new Stack<(int Indent, FieldBuilder Field)>();
        foreach (var rawLine in sectionBody.Split('\n'))
        {
            if (!TryParseFieldLine(rawLine, out var indent, out var fieldName, out var rest))
                continue;

            while (stack.Count > 0 && indent <= stack.Peek().Indent)
                stack.Pop();

            var field = new FieldBuilder(fieldName.Trim(), required)
            {
                IsArray = rest.Contains("array", StringComparison.OrdinalIgnoreCase)
            };

            if (stack.Count == 0)
            {
                var merged = AddOrMerge(roots, field);
                stack.Push((indent, merged));
                continue;
            }

            var parent = stack.Peek().Field;
            var child = parent.AddOrMergeChild(field);
            if (rest.Contains("array", StringComparison.OrdinalIgnoreCase))
                child.IsArray = true;

            stack.Push((indent, child));
        }

        return roots;
    }

    private static bool TryParseFieldLine(string rawLine, out int indent, out string fieldName, out string rest)
    {
        indent = 0;
        fieldName = string.Empty;
        rest = string.Empty;

        var match = FieldLineRegex.Match(rawLine);
        if (!match.Success)
            return false;

        indent = match.Groups["indent"].Value.Length;
        fieldName = match.Groups["name"].Value.Trim();
        rest = match.Groups["rest"].Value.Trim();
        return fieldName.Length > 0;
    }

    private static List<string> ExtractBulletLines(string? sectionBody)
    {
        if (string.IsNullOrWhiteSpace(sectionBody))
            return [];

        return sectionBody
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            .ToList();
    }

    private static JsonNode? ExtractExampleJson(string skillInstructions)
    {
        JsonNode? best = null;
        var bestScore = -1;

        foreach (Match match in JsonBlockRegex.Matches(skillInstructions))
        {
            try
            {
                var parsed = JsonNode.Parse(match.Groups["json"].Value.Trim());
                var candidate = parsed is JsonObject root && root["json"] is JsonNode jsonNode
                    ? jsonNode
                    : parsed;

                if (candidate is not JsonObject candidateObject)
                    continue;

                var score = CountJsonProperties(candidateObject);
                if (score <= bestScore)
                    continue;

                best = JsonNode.Parse(candidateObject.ToJsonString());
                bestScore = score;
            }
            catch (JsonException)
            {
                // Ignore malformed examples and continue.
            }
        }

        return best;
    }

    private static int CountJsonProperties(JsonNode? node)
        => node switch
        {
            JsonObject obj => obj.Sum(property => 1 + CountJsonProperties(property.Value)),
            JsonArray array => array.Count == 0 ? 0 : CountJsonProperties(array[0]),
            _ => 0
        };

    private static void MergeExampleFields(JsonNode? exampleJson, List<FieldBuilder> requiredBuilders, List<FieldBuilder> optionalBuilders)
    {
        if (exampleJson is not JsonObject exampleObject)
            return;

        foreach (var property in exampleObject)
        {
            var field = FindField(requiredBuilders, property.Key) ?? FindField(optionalBuilders, property.Key);
            if (field is null)
                continue;

            MergeExampleNodeIntoField(field, property.Value);
        }
    }

    private static void MergeExampleNodeIntoField(FieldBuilder field, JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                field.IsArray = true;
                if (array.Count > 0)
                    MergeExampleArrayItem(field, array[0]);
                break;

            case JsonObject obj:
                foreach (var property in obj)
                {
                    var child = field.AddOrMergeChild(new FieldBuilder(property.Key, field.Required));
                    MergeExampleNodeIntoField(child, property.Value);
                }
                break;
        }
    }

    private static void MergeExampleArrayItem(FieldBuilder field, JsonNode? item)
    {
        if (item is JsonObject obj)
        {
            foreach (var property in obj)
            {
                var child = field.AddOrMergeChild(new FieldBuilder(property.Key, field.Required));
                MergeExampleNodeIntoField(child, property.Value);
            }
        }
    }

    private static void ApplyValidationHints(
        IEnumerable<string> validationLines,
        List<FieldBuilder> requiredBuilders,
        List<FieldBuilder> optionalBuilders)
    {
        foreach (var line in validationLines)
        {
            if (!TryParseFieldLine(line, out _, out var fieldName, out var rest))
                continue;

            var field = FindField(requiredBuilders, fieldName) ?? FindField(optionalBuilders, fieldName);
            if (field is null)
                continue;

            if (rest.Contains("array of", StringComparison.OrdinalIgnoreCase))
                field.IsArray = true;

            if (!rest.Contains("Each object", StringComparison.OrdinalIgnoreCase)
                && !rest.Contains("Each key", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var childName in ExtractBacktickNames(rest))
            {
                field.AddOrMergeChild(new FieldBuilder(childName, required: true));
            }
        }
    }

    private static IEnumerable<string> ExtractBacktickNames(string text)
        => BacktickNameRegex.Matches(text)
            .Select(match => match.Groups["name"].Value.Trim())
            .Where(IsPlausibleFieldName);

    private static bool IsPlausibleFieldName(string name)
        => !string.IsNullOrWhiteSpace(name)
           && JsonFieldNameRegex.IsMatch(name)
           && !name.Equals("null", StringComparison.OrdinalIgnoreCase)
           && !name.Equals("true", StringComparison.OrdinalIgnoreCase)
           && !name.Equals("false", StringComparison.OrdinalIgnoreCase)
           && !name.Equals("unknown", StringComparison.OrdinalIgnoreCase);

    private static FieldBuilder? FindField(IEnumerable<FieldBuilder> fields, string fieldName)
    {
        foreach (var field in fields)
        {
            if (string.Equals(field.Name, fieldName, StringComparison.OrdinalIgnoreCase))
                return field;

            var child = FindField(field.Children.Values, fieldName);
            if (child is not null)
                return child;
        }

        return null;
    }

    private static FieldBuilder AddOrMerge(List<FieldBuilder> fields, FieldBuilder candidate)
    {
        var existing = FindField(fields, candidate.Name);
        if (existing is not null)
        {
            existing.Merge(candidate);
            return existing;
        }

        fields.Add(candidate);
        return candidate;
    }

    private sealed class FieldBuilder
    {
        public FieldBuilder(string name, bool required)
        {
            Name = name;
            Required = required;
        }

        public string Name { get; }

        public bool Required { get; private set; }

        public bool IsArray { get; set; }

        public Dictionary<string, FieldBuilder> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Merge(FieldBuilder other)
        {
            Required |= other.Required;
            IsArray |= other.IsArray;

            foreach (var child in other.Children.Values)
            {
                AddOrMergeChild(child);
            }
        }

        public FieldBuilder AddOrMergeChild(FieldBuilder child)
        {
            if (Children.TryGetValue(child.Name, out var existing))
            {
                existing.Merge(child);
                return existing;
            }

            Children[child.Name] = child;
            return child;
        }

        public SkillFieldContract Build()
            => new(
                Name,
                Required,
                IsArray,
                Children.Values.Select(child => child.Build()).ToList());
    }
}