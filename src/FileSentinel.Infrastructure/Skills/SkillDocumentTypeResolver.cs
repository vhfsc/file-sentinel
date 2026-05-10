using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Skills;

public static class SkillDocumentTypeResolver
{
    public static string? ResolveCanonicalDocumentType(ISkillRegistry? skillRegistry, string? rawType)
    {
        if (skillRegistry is null || string.IsNullOrWhiteSpace(rawType))
            return null;

        var trimmedType = rawType.Trim();
        if (string.Equals(trimmedType, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
            return null;

        var knownTypes = skillRegistry.GetAllSkillNames()
            .SelectMany(skillName => skillRegistry.GetSkillInfo(skillName).DocumentTypes)
            .Where(type => !string.IsNullOrWhiteSpace(type)
                && !string.Equals(type, WellKnownDocumentTypes.Unknown, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (knownTypes.Count == 0)
            return null;

        var exactMatch = knownTypes.FirstOrDefault(type => string.Equals(type, trimmedType, StringComparison.OrdinalIgnoreCase));
        if (exactMatch is not null)
            return exactMatch;

        var normalizedRawType = NormalizeTypeKey(trimmedType);
        if (string.IsNullOrEmpty(normalizedRawType))
            return null;

        var normalizedMatch = knownTypes.FirstOrDefault(type => NormalizeTypeKey(type) == normalizedRawType);
        if (normalizedMatch is not null)
            return normalizedMatch;

        var rawTokens = TokenizeType(trimmedType);
        foreach (var knownType in knownTypes)
        {
            if (rawTokens.Contains(NormalizeTypeKey(knownType)))
                return knownType;
        }

        return null;
    }

    private static string NormalizeTypeKey(string value)
        => new string(value.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static HashSet<string> TokenizeType(string value)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                     value, @"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+"))
        {
            var token = NormalizeTypeKey(match.Value);
            if (!string.IsNullOrEmpty(token))
                tokens.Add(token);
        }

        foreach (var part in value.Split([' ', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = NormalizeTypeKey(part);
            if (!string.IsNullOrEmpty(token))
                tokens.Add(token);
        }

        if (tokens.Count == 0)
        {
            var normalized = NormalizeTypeKey(value);
            if (!string.IsNullOrEmpty(normalized))
                tokens.Add(normalized);
        }

        return tokens;
    }
}