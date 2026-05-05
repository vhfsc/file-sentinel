using FileSentinel.Application.Configuration;
using FileSentinel.Application.Interfaces;
using FileSentinel.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace FileSentinel.Infrastructure.Skills;

public class FileSkillRegistry : ISkillRegistry
{
    private readonly Dictionary<string, SkillDefinition> _skills = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _typeMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _disabledSkills;
    private readonly ILogger<FileSkillRegistry> _logger;
    private readonly string _skillsDir;

    public FileSkillRegistry(IOptions<ProcessingOptions> options, ILogger<FileSkillRegistry> logger)
    {
        _logger = logger;
        _disabledSkills = new HashSet<string>(
            options.Value.DisabledSkills ?? [], StringComparer.OrdinalIgnoreCase);
        var configuredDir = string.IsNullOrWhiteSpace(options.Value.SkillsDirectory)
            ? "./skills"
            : options.Value.SkillsDirectory;
        _skillsDir = ResolveSkillsDirectory(configuredDir);

        _logger.LogInformation("Resolved skills directory to {Dir}", _skillsDir);
        LoadSkills();
    }

    internal static string ResolveSkillsDirectory(string configuredDir, string? appBaseDirectory = null)
    {
        var effectiveBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : appBaseDirectory;

        var resolvedDir = ResolveRelativeToBase(effectiveBaseDirectory, configuredDir);
        if (Path.IsPathRooted(configuredDir) || !LooksLikeSkillsPath(configuredDir))
            return resolvedDir;

        var current = new DirectoryInfo(Path.GetFullPath(effectiveBaseDirectory));
        while (current is not null)
        {
            var candidate = Path.GetFullPath(Path.Combine(current.FullName, configuredDir));
            if (Directory.Exists(candidate)
                && Directory.EnumerateFiles(candidate, "*.md").Any()
                && !candidate.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !candidate.Contains($"{Path.AltDirectorySeparatorChar}bin{Path.AltDirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return resolvedDir;
    }

    private static bool LooksLikeSkillsPath(string configuredDir)
    {
        var normalized = configuredDir.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Trim();
        return normalized.Equals("skills", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals($".{Path.DirectorySeparatorChar}skills", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith($"{Path.DirectorySeparatorChar}skills", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith($"{Path.DirectorySeparatorChar}skills{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveRelativeToBase(string appBaseDirectory, string configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return Path.GetFullPath(appBaseDirectory);

        var path = configuredPath.Trim();
        if (!Path.IsPathRooted(path))
            return Path.GetFullPath(Path.Combine(appBaseDirectory, path));

        if (OperatingSystem.IsWindows())
        {
            var root = Path.GetPathRoot(path);
            if (string.Equals(root, Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                || string.Equals(root, Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                var relativePath = path.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return Path.GetFullPath(Path.Combine(appBaseDirectory, relativePath));
            }
        }

        return Path.GetFullPath(path);
    }

    public string? GetSkillNameForDocumentType(string documentType)
    {
        var name = _typeMap.GetValueOrDefault(documentType);
        return name is not null && !_disabledSkills.Contains(name) ? name : null;
    }

    public async Task<string?> GetSkillInstructionsAsync(string skillName, CancellationToken ct = default)
    {
        if (!_skills.TryGetValue(skillName, out var skill))
            return null;

        try
        {
            // Re-read for hot reload
            var path = skill.FilePath;
            if (!File.Exists(path)) return skill.Instructions;

            var content = await File.ReadAllTextAsync(path, ct);
            var parsed = ParseSkillFile(content);
            if (parsed is not null)
            {
                skill.Instructions = parsed.Instructions;
                return parsed.Instructions;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reload skill {Skill}", skillName);
        }

        return skill.Instructions;
    }

    public async Task<string?> GetSkillFileContentsAsync(string skillName, CancellationToken ct = default)
    {
        if (!_skills.TryGetValue(skillName, out var skill))
            return null;

        // If the skill is backed by a file, return the raw file contents
        if (!string.IsNullOrEmpty(skill.FilePath) && File.Exists(skill.FilePath))
        {
            try
            {
                return await File.ReadAllTextAsync(skill.FilePath, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read skill file {Skill}", skillName);
                return null;
            }
        }

        // Fallback: construct a full skill file from the in-memory definition
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine($"name: {skill.Name}");
            if (!string.IsNullOrEmpty(skill.Description))
                sb.AppendLine($"description: {skill.Description}");
            if (skill.DocumentTypes is not null && skill.DocumentTypes.Count > 0)
            {
                sb.AppendLine("documentTypes:");
                foreach (var dt in skill.DocumentTypes)
                    sb.AppendLine($"  - \"{dt}\"");
            }
            sb.AppendLine("---");
            sb.AppendLine();
            sb.Append(skill.Instructions ?? "");
            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to construct skill content for {Skill}", skillName);
            return null;
        }
    }

    public IReadOnlyList<string> GetLoadedSkillNames()
        => _skills.Keys.Where(k => !_disabledSkills.Contains(k)).ToList();

    public IReadOnlyList<string> GetAllSkillNames()
        => _skills.Keys.ToList();

    public bool IsSkillDisabled(string skillName)
        => _disabledSkills.Contains(skillName);

    public (string Description, IReadOnlyList<string> DocumentTypes) GetSkillInfo(string skillName)
    {
        if (!_skills.TryGetValue(skillName, out var skill))
            return ("", []);
        return (skill.Description, skill.DocumentTypes);
    }

    public async Task SaveSkillAsync(string fileName, string content, CancellationToken ct = default)
    {
        if (!Directory.Exists(_skillsDir))
            Directory.CreateDirectory(_skillsDir);

        var filePath = Path.Combine(_skillsDir, fileName.EndsWith(".md") ? fileName : $"{fileName}.md");
        await File.WriteAllTextAsync(filePath, content, ct);
        _logger.LogInformation("Saved skill file: {FilePath}", filePath);

        // Re-parse and register the skill
        var skill = ParseSkillFile(content);
        if (skill is not null)
        {
            skill.FilePath = filePath;
            _skills[skill.Name] = skill;

            if (skill.DocumentTypes is not null)
            {
                foreach (var dt in skill.DocumentTypes)
                {
                    _typeMap[dt] = skill.Name;
                }
            }

            _logger.LogInformation("Registered skill: {Name} (hot-reload from save)", skill.Name);
        }
        else
        {
            _logger.LogWarning("Saved skill file {FilePath} but frontmatter parse failed — skill will not be registered until the file is corrected.", filePath);
        }
    }

    private void LoadSkills()
    {
        if (!Directory.Exists(_skillsDir))
        {
            _logger.LogInformation("Skills directory not found: {Dir}", _skillsDir);
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_skillsDir, "*.md"))
        {
            try
            {
                var content = File.ReadAllText(file);
                var skill = ParseSkillFile(content);
                if (skill is null)
                {
                    _logger.LogWarning("Skipped skill file {File}: frontmatter parse failed. Ensure the file starts with '---', has a valid 'name' field, and keeps all extra content in the body after the closing '---'.", Path.GetFileName(file));
                    continue;
                }

                skill.FilePath = file;
                _skills[skill.Name] = skill;

                if (skill.DocumentTypes is not null)
                {
                    foreach (var dt in skill.DocumentTypes)
                    {
                        _typeMap[dt] = skill.Name;
                    }
                }

                _logger.LogInformation("Loaded skill: {Name} from {File}", skill.Name, Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load skill from {File}", file);
            }
        }

        _logger.LogInformation("Loaded {Count} skills", _skills.Count);
    }

    private SkillDefinition? ParseSkillFile(string content)
    {
        // Parse YAML frontmatter between --- markers
        if (!content.StartsWith("---")) return null;

        var endMarker = content.IndexOf("---", 3);
        if (endMarker < 0) return null;

        var yaml = content[3..endMarker].Trim();
        var body = content[(endMarker + 3)..].Trim();

        try
        {
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();

            var frontmatter = deserializer.Deserialize<SkillFrontmatter>(yaml);
            if (frontmatter is null || string.IsNullOrEmpty(frontmatter.Name))
                return null;

            return new SkillDefinition
            {
                Name = frontmatter.Name,
                Description = frontmatter.Description ?? "",
                DocumentTypes = frontmatter.DocumentTypes ?? [],
                Instructions = body
            };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "YAML parse error in skill file");
            return null;
        }
    }
}

internal class SkillFrontmatter
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public List<string>? DocumentTypes { get; set; }
    public string? Version { get; set; }
}

internal class SkillDefinition
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> DocumentTypes { get; set; } = [];
    public string Instructions { get; set; } = "";
    public string FilePath { get; set; } = "";
}
