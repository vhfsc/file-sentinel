# Skill Learning & Creation — Design Plan

**Date:** 2026-04-12  
**Status:** Planned (Phase 2)  
**References:** ADR-015, ADR-016, PROJECT-PLAN.md

---

## 1. Overview

File Sentinel skills are currently static `.md` files with YAML frontmatter. This document defines how skills evolve through two mechanisms:

1. **Skill Learning** — Existing skills improve automatically when users correct classifications or extractions  
2. **Skill Creation** — Users describe new file types/patterns via chat, and the AI agent generates a new skill `.md` file

---

## 2. Skill Learning (Correction → Improvement Pipeline)

### Flow

```
User corrects extraction → Correction stored in DB → Threshold reached (N corrections)
  → LLM analyzes corrections → Generates improved SKILL.md → New version saved
  → Old version archived → Hot-reload picks up new skill
```

### Key Components

| Component | Purpose |
|-----------|---------|
| `ISkillLearningService` | Orchestrates the correction → improvement pipeline |
| `SkillVersion` entity | Tracks prompt evolution with version history |
| `CorrectionRecord` entity | Stores user corrections with before/after data |
| `SkillEvolutionHandler` | Uses LLM to analyze corrections and improve skill prompts |

### Correction Record

```csharp
public class CorrectionRecord
{
    public Guid Id { get; set; }
    public Guid ProcessedFileId { get; set; }
    public string SkillName { get; set; } = "";
    public string FieldName { get; set; } = "";        // e.g., "DocumentType", "Amount", "Tags"
    public string OriginalValue { get; set; } = "";     // What the AI extracted
    public string CorrectedValue { get; set; } = "";    // What the user corrected it to
    public string? UserNotes { get; set; }               // Optional explanation
    public DateTime CorrectedAt { get; set; }
}
```

### Skill Version

```csharp
public class SkillVersion
{
    public Guid Id { get; set; }
    public string SkillName { get; set; } = "";
    public int Version { get; set; } = 1;
    public string InstructionsSnapshot { get; set; } = "";  // SKILL.md content
    public string? CorrectionsSummary { get; set; }         // What corrections triggered this version
    public int CorrectionsApplied { get; set; }
    public DateTime CreatedAt { get; set; }
}
```

### Learning Trigger Logic

- Corrections are accumulated per skill
- When `N` corrections are stored (configurable, default: 5), the learning pipeline fires
- The LLM receives: current skill instructions + all pending corrections
- LLM generates an improved version of the skill prompt
- New version is written to disk and hot-reloaded
- Previous version is archived in the `SkillVersion` table

### Interface

```csharp
public interface ISkillLearningService
{
    Task RecordCorrectionAsync(Guid fileId, string skillName,
        string fieldName, string originalValue, string correctedValue,
        string? userNotes = null, CancellationToken ct = default);

    Task<Result> TriggerSkillImprovementAsync(string skillName,
        CancellationToken ct = default);

    Task<IReadOnlyList<CorrectionRecord>> GetPendingCorrectionsAsync(
        string skillName, CancellationToken ct = default);
}
```

---

## 3. Skill Creation (AI-Assisted via Chat)

### Flow

```
User describes new file type in chat → Chat handler detects skill creation intent
  → Guided conversation collects: name, description, document types, extraction fields
  → LLM generates SKILL.md file → User reviews/approves → Saved to skills directory
  → Hot-reload picks up new skill → Ready to use immediately
```

### Chat Integration

The RAG chat handler should detect when the user is asking to create/manage skills:

- "I want to organize my tax documents" → Skill creation intent
- "Create a skill for medical records" → Direct skill creation
- "The invoice skill should also extract the due date" → Skill improvement intent

### Meta-Skill: `skill-creator.md`

A special skill that instructs the LLM how to create other skills:

```yaml
---
name: skill-creator
description: "Meta-skill that generates new SKILL.md files from user descriptions"
documentTypes: []
---
```

This skill's prompt would include:
- The SKILL.md format specification (YAML frontmatter + instructions body)
- Examples of existing skills for reference
- Guidelines for writing effective extraction prompts
- The available DocumentType enum values (or guidance on extending them)

### Conversation Flow Example

```
User: I want to organize my medical lab results
Agent: I can help create a skill for that! Let me ask a few questions:
       1. What file formats are these usually in? (PDF, image, text)
       2. What information should I extract? (e.g., test date, results, doctor name)
       3. How should these files be tagged?

User: They're usually PDFs. Extract the lab name, test date, test type, and results.
      Tag them as "medical" and "lab-results"

Agent: Got it! I've created a new skill "lab-results-processor". Here's what it does:
       - Targets: PDF files classified as "LabResult"
       - Extracts: lab_name, test_date, test_type, results (array)
       - Tags: medical, lab-results
       - Saved to: ./skills/lab-results-processor.md
       
       Would you like me to process any existing files with this skill?
```

---

## 4. Implementation Priority

| Feature | Priority | Phase | Complexity |
|---------|----------|-------|------------|
| Correction recording (store corrections in DB) | P1 | 2.1 | Low |
| Skill versioning (track prompt history) | P1 | 2.1 | Low |
| Manual skill editing via TUI | P2 | 2.1 | Medium |
| LLM-driven skill improvement from corrections | P1 | 2.2 | Medium |
| Chat-based skill creation (guided) | P2 | 2.3 | High |
| Meta-skill for skill generation | P2 | 2.3 | Medium |
| DocumentType enum extension at runtime | P3 | 3.0 | High |

---

## 5. Current Extensibility Points (Already Implemented)

- `ISkillRegistry` interface — supports adding new skill sources
- `FileSkillRegistry` — hot-reload from disk (watches `skills/` directory)
- `SkillFrontmatter` — YAML parsing for skill metadata
- `ILlmService.GenerateAsync` — can generate new skill content
- `RagQueryHandler` — chat entry point where skill creation intents can be detected
- `LlmOptions.SkillsDirectory` — configurable skills path
- `ProcessingOptions.EnableHotReload` — hot reload already supported

---

## 6. Interfaces Added for Future Implementation

The following interfaces have been added to `ISkillRegistry` to support future learning:

```csharp
// In ISkillRegistry (future extension)
Task SaveSkillAsync(string name, string content, CancellationToken ct = default);
Task<IReadOnlyList<string>> GetAllSkillContentsAsync(CancellationToken ct = default);
```

These allow the chat handler and learning service to create/update skills programmatically.
