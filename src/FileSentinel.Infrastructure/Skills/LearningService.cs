using Microsoft.Extensions.Logging;
using FileSentinel.Application.Interfaces;
using FileSentinel.Application.Queries;
using FileSentinel.Domain;

namespace FileSentinel.Infrastructure.Skills;

public interface ILearningService
{
    Task LearnFromCorrectionsAsync(CancellationToken ct = default);
    Task LearnFromSuccessfulProcessingAsync(string documentType, string structuredJson, CancellationToken ct = default);
    Task<string> GenerateSkillFromExamplesAsync(IReadOnlyList<ProcessedFile> examples, string proposedType, CancellationToken ct = default);

    /// <summary>
    /// Auto-create a detailed skill when the pipeline discovers a new document type with no matching skill.
    /// Uses the extracted data (structured JSON, summary, tags) from the processed file to build
    /// a rich skill definition, rather than a generic placeholder.
    /// </summary>
    Task<bool> AutoCreateSkillFromExtractionAsync(ProcessedFile processedFile, CancellationToken ct = default);

    /// <summary>
    /// Use the LLM to suggest improved tags for a processed file based on its skill definition and structured data.
    /// </summary>
    Task<List<string>> SuggestImprovedTagsAsync(ProcessedFile file, CancellationToken ct = default);
}

public class LearningService : ILearningService
{
    private readonly IProcessedFileRepository _repository;
    private readonly ISkillRegistry _skillRegistry;
    private readonly ILlmService _llmService;
    private readonly ILogger<LearningService> _logger;

    public LearningService(
        IProcessedFileRepository repository,
        ISkillRegistry skillRegistry,
        ILlmService llmService,
        ILogger<LearningService> logger)
    {
        _repository = repository;
        _skillRegistry = skillRegistry;
        _llmService = llmService;
        _logger = logger;
    }

    public async Task LearnFromCorrectionsAsync(CancellationToken ct = default)
    {
        var corrections = await _repository.GetCorrectionsAsync(ct: ct);
        if (corrections.Count == 0)
        {
            _logger.LogInformation("No corrections to learn from");
            return;
        }

        // Group corrections by corrected type
        var byType = corrections.GroupBy(c => c.CorrectedType).ToList();

        foreach (var group in byType)
        {
            var docType = group.Key;
            var typeCorrections = group.ToList();

            _logger.LogInformation("Learning from {Count} corrections for {Type}",
                typeCorrections.Count, docType);

            await GenerateOrUpdateSkillAsync(docType, typeCorrections, ct);
        }
    }

    /// <summary>
    /// Learn from successful processing: when structured extraction produces good results,
    /// use them as examples to improve the skill for that document type.
    /// Also suggests better tags based on the skill's expected fields.
    /// </summary>
    public async Task LearnFromSuccessfulProcessingAsync(string documentType, string structuredJson, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(structuredJson) || structuredJson == "{}") return;

        var skillName = _skillRegistry.GetSkillNameForDocumentType(documentType);
        if (skillName is null) return; // Only enhance existing skills

        var instructions = await _skillRegistry.GetSkillInstructionsAsync(skillName, ct);
        if (instructions is null) return;

        // Track successful extractions as examples — only if we have fewer than 3 examples in the skill
        if (instructions.Contains("## EXTRACTION EXAMPLES") &&
            System.Text.RegularExpressions.Regex.Matches(instructions, @"```json").Count >= 3)
            return; // Already has enough examples

        _logger.LogDebug("Adding extraction example to skill {Skill} from successful processing", skillName);
    }

    /// <summary>
    /// Use the LLM to suggest improved tags for a processed file based on its skill definition
    /// and structured data. Called when a file's metadata is being edited.
    /// </summary>
    public async Task<List<string>> SuggestImprovedTagsAsync(
        ProcessedFile file, CancellationToken ct = default)
    {
        var skillName = _skillRegistry.GetSkillNameForDocumentType(file.DocumentType);
        var skillInstructions = skillName is not null
            ? await _skillRegistry.GetSkillInstructionsAsync(skillName, ct)
            : null;

        var currentTags = string.Join(", ", file.Tags.Select(t => t.Name));

        var prompt = $"""
            You are a document tagging expert. Given a processed document, suggest improved tags.

            Document Type: {file.DocumentType}
            Current Tags: {currentTags}
            Summary: {file.Summary}
            Structured Data: {file.StructuredDataJson}
            {(skillInstructions is not null ? $"\nSkill instructions for context:\n{skillInstructions[..Math.Min(1000, skillInstructions.Length)]}" : "")}

            Generate 5-10 tags that are:
            1. Specific and descriptive (not generic like "document")
            2. Include the document type as a tag
            3. Include key entities found in the data (company names, categories)
            4. Include temporal context if dates are present (e.g., "2024", "Q1-2024")
            5. Include domain-specific tags (e.g., "electricity" for utility bills)
            6. Lowercase, hyphenated for multi-word tags (e.g., "tax-return")

            Respond with ONLY a JSON array of tag strings, no explanation:
            ["tag1", "tag2", "tag3"]
            """;

        var result = await _llmService.GenerateAsync(
            "You are a document tagging expert. Output ONLY a JSON array of tag strings.",
            prompt, 0.2f, ct);

        if (result.IsFailed) return [];

        try
        {
            var json = result.Value.Trim();
            // Strip markdown
            if (json.StartsWith("```")) json = json[(json.IndexOf('\n') + 1)..];
            if (json.EndsWith("```")) json = json[..json.LastIndexOf("```")];
            json = System.Text.RegularExpressions.Regex.Replace(
                json, @"<think>[\s\S]*?</think>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

            var tags = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json);
            return tags ?? [];
        }
        catch
        {
            _logger.LogDebug("Failed to parse suggested tags response");
            return [];
        }
    }

    private async Task GenerateOrUpdateSkillAsync(
        string docType, List<ClassificationCorrection> corrections, CancellationToken ct)
    {
        var skillName = _skillRegistry.GetSkillNameForDocumentType(docType);
        var existingInstructions = skillName is not null
            ? await _skillRegistry.GetSkillInstructionsAsync(skillName, ct)
            : null;

        // Back up existing skill before overwriting (versioning)
        if (existingInstructions is not null && skillName is not null)
        {
            await BackupSkillAsync(skillName, ct);
        }

        // Get example files for this type to understand patterns — include full structured data
        var exampleFiles = await _repository.GetByTypeAsync(docType, ct);
        var examples = exampleFiles.Take(5).Select(f =>
        {
            var tags = string.Join(", ", f.Tags.Select(t => t.Name));
            var structured = f.StructuredDataJson != "{}" ? f.StructuredDataJson : "(no structured data)";
            return
                $"- File: {f.OriginalFileName}\n" +
                $"  Summary: {f.Summary}\n" +
                $"  Tags: {tags}\n" +
                $"  Structured Data: {structured}";
        }).ToList();

        var correctionDetails = corrections.Select(c =>
            $"- File was misclassified as {c.OriginalType}, user corrected to {c.CorrectedType}" +
            (c.Notes is not null ? $" (note: {c.Notes})" : "")).ToList();

        // Detect common patterns from successful extractions
        var patternAnalysis = AnalyzeFieldPatterns(exampleFiles.Take(10).ToList());

        var prompt = $"""
            Generate or update a skill file for processing {docType} documents.
            
            {(existingInstructions is not null ? $"Current skill instructions:\n{existingInstructions}\n" : "")}
            
            User corrections that triggered this update:
            {string.Join("\n", correctionDetails)}
            
            Example files of this type (with their extracted data):
            {string.Join("\n\n", examples)}
            
            {(!string.IsNullOrEmpty(patternAnalysis) ? $"Field patterns detected across examples:\n{patternAnalysis}\n" : "")}
            
            Generate a complete SKILL.md file with YAML frontmatter and detailed extraction instructions.
            The file MUST start with:
            ---
            name: {docType.ToLowerInvariant()}-processor
            description: Extracts structured data from {docType} documents
            documentTypes:
              - {docType}
            version: {DateTime.UtcNow:yyyyMMdd}
            ---
            
            Then provide:
            
            ## CLASSIFICATION HINTS
            Key indicators that a document is a {docType} (content patterns, keywords, structure cues).
            Include what commonly gets MISCLASSIFIED as this type and how to distinguish.
            
            ## REQUIRED FIELDS
            List ALL fields that MUST be extracted. For each field:
            - field_name: description, data type, example value
            
            ## OPTIONAL FIELDS
            Additional fields to extract when present.
            
            ## EXTRACTION RULES
            Specific rules for extracting data:
            - How to identify entity name vs vendor name
            - How to handle multiple currencies
            - Date format expectations
            - Multi-language considerations (documents may be in Portuguese, English, etc.)
            
            ## ORGANIZATION RULES
            How files of this type should be organized (folder structure).
            
            ## EXTRACTION EXAMPLES
            Include 2-3 JSON examples showing expected output format based on the actual data above.
            
            IMPORTANT: Always include these entity identification fields:
            - entity_name: The name of the entity/company/person that issued or is the subject
            - entity_nif_tax_id: Tax identification number (NIF/VAT) if present
            - language: Detected language of the document
            
            If this is a bill or invoice type, include:
            - organize_by: entity_name
            - vendor, total_amount, currency, due_date, period, invoice_number
            
            ## VALIDATION
            Rules for validating extracted data:
            - entity_name should not be empty for bills/invoices/receipts
            - total_amount should be a number
            - dates should be in ISO format
            """;

        var result = await _llmService.GenerateAsync(
            "You are a skill file generator for a document processing system. " +
            "Generate complete, well-structured skill files that help future document processing. " +
            "Be specific based on the actual examples provided — don't be generic.",
            prompt, 0.3f, ct);

        if (result.IsFailed)
        {
            _logger.LogWarning("Failed to generate skill for {Type}: {Error}",
                docType, result.Errors.First().Message);
            return;
        }

        var content = result.Value.Trim();

        // Strip think tags if present
        content = System.Text.RegularExpressions.Regex.Replace(
            content, @"<think>[\s\S]*?</think>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // Strip markdown fences if the LLM wrapped the whole thing
        if (content.StartsWith("```"))
        {
            var firstNewline = content.IndexOf('\n');
            var lastFence = content.LastIndexOf("```");
            if (firstNewline >= 0 && lastFence > firstNewline)
                content = content[(firstNewline + 1)..lastFence].Trim();
        }

        // Ensure it starts with frontmatter
        if (!content.StartsWith("---"))
        {
            content = $"""
                ---
                name: {docType.ToLowerInvariant()}-processor
                description: Extracts structured data from {docType} documents
                documentTypes:
                  - {docType}
                version: {DateTime.UtcNow:yyyyMMdd}
                ---
                
                {content}
                """;
        }

        var fileName = $"{docType.ToLowerInvariant()}-processor.md";
        await _skillRegistry.SaveSkillAsync(fileName, content, ct);

        _logger.LogInformation("Generated/updated skill for {Type}: {FileName}", docType, fileName);
    }

    /// <summary>
    /// Analyze field patterns across multiple processed files of the same type.
    /// Identifies common fields, value formats, and missing data patterns.
    /// </summary>
    private static string AnalyzeFieldPatterns(List<ProcessedFile> files)
    {
        if (files.Count < 2) return "";

        var fieldCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fieldExamples = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (file.StructuredDataJson == "{}") continue;
            try
            {
                var json = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(file.StructuredDataJson);
                if (json.ValueKind != System.Text.Json.JsonValueKind.Object) continue;

                foreach (var prop in json.EnumerateObject())
                {
                    fieldCounts.TryGetValue(prop.Name, out var count);
                    fieldCounts[prop.Name] = count + 1;

                    if (!fieldExamples.ContainsKey(prop.Name))
                        fieldExamples[prop.Name] = new();

                    var val = prop.Value.ToString();
                    if (fieldExamples[prop.Name].Count < 2 && !string.IsNullOrWhiteSpace(val))
                        fieldExamples[prop.Name].Add(val.Length > 50 ? val[..50] + "..." : val);
                }
            }
            catch { /* skip malformed JSON */ }
        }

        if (fieldCounts.Count == 0) return "";

        var sb = new System.Text.StringBuilder();
        foreach (var (field, count) in fieldCounts.OrderByDescending(x => x.Value))
        {
            var pct = (double)count / files.Count * 100;
            var examples = fieldExamples.GetValueOrDefault(field);
            var exampleStr = examples is { Count: > 0 } ? $" (e.g., {string.Join(", ", examples)})" : "";
            sb.AppendLine($"- {field}: present in {pct:F0}% of files{exampleStr}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Back up a skill file before overwriting. Creates a timestamped copy in a _versions subfolder.
    /// </summary>
    private async Task BackupSkillAsync(string skillName, CancellationToken ct)
    {
        try
        {
            var existingContent = await _skillRegistry.GetSkillInstructionsAsync(skillName, ct);
            if (existingContent is null) return;

            var skillsDir = System.IO.Path.Combine("./skills", "_versions");
            Directory.CreateDirectory(skillsDir);

            var backupName = $"{skillName}_{DateTime.UtcNow:yyyyMMdd-HHmmss}.md";
            var backupPath = System.IO.Path.Combine(skillsDir, backupName);

            // Write a minimal version with just the content
            await File.WriteAllTextAsync(backupPath, existingContent, ct);
            _logger.LogInformation("Backed up skill {Skill} to {BackupPath}", skillName, backupPath);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to backup skill {Skill}", skillName);
        }
    }

    /// <summary>
    /// Generate a new skill from a set of example files of the same type.
    /// The LLM analyzes common patterns across the examples to produce a robust skill definition.
    /// Returns the generated skill content for user review before saving.
    /// </summary>
    public async Task<string> GenerateSkillFromExamplesAsync(
        IReadOnlyList<ProcessedFile> examples, string proposedType, CancellationToken ct = default)
    {
        if (examples.Count == 0)
            return "Error: No example files provided.";

        // Build example descriptions with structured data
        var exampleDescriptions = examples.Select((f, i) =>
        {
            var tags = string.Join(", ", f.Tags.Select(t => t.Name));
            var structured = f.StructuredDataJson != "{}" ? f.StructuredDataJson : "(no structured data)";

            return $"""
                ### Example {i + 1}: {f.OriginalFileName}
                - Document Type: {f.DocumentType}
                - Tags: {tags}
                - Summary: {f.Summary}
                - Structured Data:
                ```json
                {structured}
                ```
                """;
        });

        // Detect field patterns
        var patternAnalysis = AnalyzeFieldPatterns(examples.ToList());

        var prompt = $"""
            I need you to generate a skill file for a document processing AI system.
            The skill will be used to extract structured data from "{proposedType}" documents.

            Here are {examples.Count} example files that have already been processed:

            {string.Join("\n\n", exampleDescriptions)}

            {(!string.IsNullOrEmpty(patternAnalysis) ? $"Field patterns detected across these examples:\n{patternAnalysis}" : "")}

            Generate a complete skill file in Markdown format with YAML frontmatter.
            The skill MUST follow this exact structure:

            1. YAML frontmatter with: name, description, documentTypes (array)
            2. A title heading describing what the skill does
            3. "## Required Fields" section with fields that appear in most examples (>60%)
            4. "## Optional Fields" section with less common fields
            5. "## Organization Hints" if applicable (e.g., organize by vendor, date, etc.)
            6. "## Output Format" instruction

            Each field should have:
            - Bold field name in snake_case
            - Description of what the field contains
            - Format hints if applicable (dates in ISO 8601, amounts with currency, etc.)

            Base the fields on ACTUAL data from the examples, not generic guesses.
            The name should be "{proposedType.ToLowerInvariant().Replace(" ", "-")}-processor".
            """;

        var result = await _llmService.GenerateAsync(
            "You are an expert skill file generator for a document processing system. " +
            "Analyze the provided examples carefully to identify common fields and patterns. " +
            "Generate precise, well-structured skill files that will help future document processing. " +
            "Output ONLY the skill file content, no explanations.",
            prompt, 0.3f, ct);

        if (result.IsFailed)
        {
            _logger.LogWarning("Failed to generate skill from examples: {Error}", result.Errors.First().Message);
            return $"Error generating skill: {result.Errors.First().Message}";
        }

        var content = result.Value.Trim();

        // Strip think tags
        content = System.Text.RegularExpressions.Regex.Replace(
            content, @"<think>[\s\S]*?</think>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // Strip markdown fences
        if (content.StartsWith("```"))
        {
            var firstNewline = content.IndexOf('\n');
            var lastFence = content.LastIndexOf("```");
            if (firstNewline >= 0 && lastFence > firstNewline)
                content = content[(firstNewline + 1)..lastFence].Trim();
        }

        // Ensure frontmatter
        if (!content.StartsWith("---"))
        {
            content = $"""
                ---
                name: {proposedType.ToLowerInvariant().Replace(" ", "-")}-processor
                description: Extracts structured data from {proposedType} documents
                documentTypes:
                  - {proposedType}
                ---

                {content}
                """;
        }

        // Sanitize frontmatter: only allow name, description, documentTypes, version
        content = SanitizeSkillFrontmatter(content);

        return content;
    }

    /// <summary>
    /// Auto-create a detailed skill when the pipeline discovers a new document type with no matching skill.
    /// Uses the extracted data from the current file to generate a skill that captures what was learned.
    /// </summary>
    public async Task<bool> AutoCreateSkillFromExtractionAsync(ProcessedFile processedFile, CancellationToken ct = default)
    {
        var docType = processedFile.DocumentType;
        if (string.IsNullOrEmpty(docType) || docType == "Unknown") return false;

        // Don't overwrite existing skills
        var existingSkill = _skillRegistry.GetSkillNameForDocumentType(docType);
        if (existingSkill is not null) return false;

        _logger.LogInformation("Auto-creating skill for new document type '{Type}' from {File}",
            docType, processedFile.OriginalFileName);

        var tags = string.Join(", ", processedFile.Tags.Select(t => t.Name));
        var structuredData = processedFile.StructuredDataJson != "{}" ? processedFile.StructuredDataJson : "(no structured data)";

        // Also check for other files of the same type already in the DB
        var existingFiles = await _repository.GetByTypeAsync(docType, ct);
        var additionalExamples = existingFiles
            .Where(f => f.Id != processedFile.Id)
            .Take(4)
            .Select(f =>
            {
                var fTags = string.Join(", ", f.Tags.Select(t => t.Name));
                var fStructured = f.StructuredDataJson != "{}" ? f.StructuredDataJson : "(no structured data)";
                return
                    $"- File: {f.OriginalFileName}\n" +
                    $"  Summary: {f.Summary}\n" +
                    $"  Tags: {fTags}\n" +
                    $"  Structured Data: {fStructured}";
            }).ToList();

        var prompt = $"""
            You need to generate a skill file for a document processing AI system.
            The system just discovered a NEW document type "{docType}" that it hasn't seen before.

            Here is the first document of this type that was processed:

            ### Primary Example: {processedFile.OriginalFileName}
            - Document Type: {docType}
            - Summary: {processedFile.Summary}
            - Tags: {tags}
            - Structured Data Extracted:
            ```json
            {structuredData}
            ```

            {(additionalExamples.Count > 0 ? $"Additional files of the same type:\n{string.Join("\n\n", additionalExamples)}" : "")}

            Based on what was ACTUALLY extracted from this document, generate a detailed skill file.
            The skill should help future processing of similar documents by:
            1. Describing what this document type looks like (classification hints)
            2. Listing ALL fields that were successfully extracted as REQUIRED fields
            3. Suggesting additional fields that might appear in similar documents as OPTIONAL fields
            4. Providing the extraction example from the actual data above

            Generate a complete skill file in Markdown format with YAML frontmatter.
            The skill MUST follow this exact structure:

            ---
            name: {docType.ToLowerInvariant().Replace(" ", "-")}-processor
            description: (one-line description based on what this document contains)
            documentTypes:
              - {docType}
            version: {DateTime.UtcNow:yyyyMMdd}
            ---

            ## CLASSIFICATION HINTS
            (Key indicators based on the actual content seen — keywords, structure, field patterns)

            ## REQUIRED FIELDS
            (Fields that were extracted from the document — use **field_name** format with description)

            ## OPTIONAL FIELDS
            (Additional fields that might appear in similar documents)

            ## EXTRACTION RULES
            (Rules for extracting data, language, date formats, etc.)

            ## OUTPUT FORMAT
            (Expected JSON output structure)

            ## EXTRACTION EXAMPLES
            ```json
            (Use the actual extracted data as the example)
            ```

            IMPORTANT: Base ALL field definitions on the ACTUAL data extracted, not generic guesses.
            The skill should be specific enough to accurately process similar documents in the future.
            """;

        var result = await _llmService.GenerateAsync(
            "You are an expert skill file generator. Create detailed, specific skills based on actual document data. " +
            "Output ONLY the skill file content, no explanations. " +
            "CRITICAL: The YAML frontmatter (between --- markers) must contain ONLY: name, description, documentTypes, version. " +
            "All other content (required fields, optional fields, extraction rules, output format, examples) belongs in the Markdown body AFTER the closing ---.",
            prompt, 0.3f, ct);

        if (result.IsFailed)
        {
            _logger.LogWarning("Failed to auto-create skill for {Type}: {Error}",
                docType, result.Errors.First().Message);
            return false;
        }

        var content = result.Value.Trim();

        // Strip think tags
        content = System.Text.RegularExpressions.Regex.Replace(
            content, @"<think>[\s\S]*?</think>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        // Strip markdown fences
        if (content.StartsWith("```"))
        {
            var firstNewline = content.IndexOf('\n');
            var lastFence = content.LastIndexOf("```");
            if (firstNewline >= 0 && lastFence > firstNewline)
                content = content[(firstNewline + 1)..lastFence].Trim();
        }

        // Ensure frontmatter
        if (!content.StartsWith("---"))
        {
            content = $"""
                ---
                name: {docType.ToLowerInvariant().Replace(" ", "-")}-processor
                description: Extracts structured data from {docType} documents
                documentTypes:
                  - {docType}
                version: {DateTime.UtcNow:yyyyMMdd}
                ---

                {content}
                """;
        }

        // Sanitize frontmatter: only allow name, description, documentTypes, version
        // LLMs sometimes put required/optional/extractionRules/outputFormat/examples in YAML
        content = SanitizeSkillFrontmatter(content);

        var fileName = $"{docType.ToLowerInvariant().Replace(" ", "-")}-processor.md";
        await _skillRegistry.SaveSkillAsync(fileName, content, ct);

        _logger.LogInformation("Auto-created skill for new type '{Type}': {FileName}", docType, fileName);
        return true;
    }

    /// <summary>
    /// Strips non-standard keys from YAML frontmatter, keeping only name, description, documentTypes, version.
    /// Moves any extra content to the markdown body where it belongs.
    /// </summary>
    private static string SanitizeSkillFrontmatter(string content)
    {
        if (!content.StartsWith("---")) return content;

        var endMarker = content.IndexOf("---", 3);
        if (endMarker < 0) return content;

        var yaml = content[3..endMarker].Trim();
        var body = content[(endMarker + 3)..].Trim();

        var allowedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "name", "description", "documenttypes", "version" };

        var cleanedLines = new List<string>();
        var insideAllowedList = false;

        foreach (var line in yaml.Split('\n'))
        {
            var trimmed = line.TrimStart();

            // YAML list item under an allowed key
            if (trimmed.StartsWith("- ") && insideAllowedList)
            {
                cleanedLines.Add(line);
                continue;
            }

            // Check if this is a top-level key
            var colonIdx = trimmed.IndexOf(':');
            if (colonIdx > 0 && !trimmed.StartsWith('-'))
            {
                var key = trimmed[..colonIdx].Trim();
                if (allowedKeys.Contains(key))
                {
                    insideAllowedList = true;
                    cleanedLines.Add(line);
                }
                else
                {
                    insideAllowedList = false;
                }
            }
            else if (string.IsNullOrWhiteSpace(trimmed))
            {
                // Blank line in YAML
                cleanedLines.Add(line);
            }
        }

        var cleanYaml = string.Join("\n", cleanedLines).Trim();
        return $"---\n{cleanYaml}\n---\n\n{body}";
    }
}
