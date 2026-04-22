# File Sentinel — Copilot Instructions

## Project Overview

File Sentinel is an AI-powered file organization agent. It watches a folder for new files (PDF, images, text, DOCX), processes them through an LLM pipeline to classify, extract structured data, and store them in a searchable archive with RAG chat capabilities.

## Architecture

- **Vertical Slice Architecture** — feature folders under `Features/`, not layer folders
- **CQRS via Wolverine** — commands and queries dispatched through `IMessageBus`
- **Wolverine Saga** — file processing pipeline as a state machine with compensation
- **SKILL.md Standard** — declarative skill definitions for document type processors in `skills/` directory

## Core Patterns (MUST follow)

### Result Pattern (FluentResults)
Every public method that can fail MUST return `Result<T>`:
```csharp
public async Task<Result<string>> GenerateAsync(...) // ✓
public async Task<string> GenerateAsync(...)          // ✗ NEVER
```

### FluentValidation
Two tiers:
- `CommandValidator` — field-level rules (required, range, format)
- `BusinessRuleValidator` — domain rules (uniqueness, state transitions)

### IOptions<T> with DataAnnotations
All configuration classes use `[Required]` attributes and `ValidateOnStart()`.

### Structured Logging (Serilog)
Use semantic logging with named properties:
```csharp
_logger.LogInformation("Processing {FileName} as {DocumentType}", file.Name, type);
```
Never string interpolation in log messages.

## LLM Abstraction (CRITICAL)

The app is **completely LLM-agnostic**. Three providers:
1. **Ollama** — local inference via OllamaSharp → `IChatClient`
2. **OpenAI** — cloud API via OpenAI SDK → `IChatClient`
3. **LlamaSharp** — embedded inference, no server needed

All LLM access goes through `ILlmService` and `IEmbeddingService` interfaces.
**NEVER** reference OllamaSharp, OpenAI, or LlamaSharp outside the Infrastructure project.

### GPU Gate
All LLM calls go through `SemaphoreSlim(1, 1)` to prevent VRAM thrashing:
```csharp
await _gpuGate.WaitAsync(ct);
try { /* LLM call */ }
finally { _gpuGate.Release(); }
```

## Project Structure

```
src/
├── FileSentinel.Domain/          # Entities, enums — zero dependencies
├── FileSentinel.Application/     # Interfaces, commands, queries, validators, options
├── FileSentinel.Infrastructure/  # EF Core, LLM providers, vector store, skill registry
├── FileSentinel.Console/         # Terminal.Gui views, Program.cs, appsettings.json
└── FileSentinel.Tests/           # xUnit + NSubstitute + FluentAssertions
```

## Key Interfaces

| Interface | Purpose | Location |
|-----------|---------|----------|
| `ILlmService` | Text/JSON/Vision generation | Application/Interfaces |
| `IEmbeddingService` | Vector embedding generation | Application/Interfaces |
| `IVectorStore` | Similarity search (sqlite-vec) | Application/Interfaces |
| `IRetrievalService` | Hybrid SQL + vector retrieval | Application/Interfaces |
| `ISkillRegistry` | SKILL.md loading and lookup | Application/Interfaces |
| `ISystemLoadMonitor` | CPU/GPU load for throttling | Application/Interfaces |
| `ILlmProviderFactory` | Runtime provider creation | Application/Interfaces |

## File Processing Pipeline (Wolverine Saga)

```
FileDetected → DetectFileType → ExtractContent → ClassifyDocument 
    → ExtractStructuredData → StoreProcessedFile → [Completed]
    
On failure: MoveToFailedFolder (compensation)
```

State machine in `FileProcessingState`. Each step is a Wolverine command handler.

## RAG System

- Query parser with shortcodes: `#invoices`, `#receipts`, `@today`, `@thismonth`
- Hybrid retrieval: SQL keyword search + vector similarity search
- Reciprocal Rank Fusion (RRF) to merge results
- LLM generation from retrieved context (temperature: 0.1)

## Testing Standards

- **xUnit** — test framework
- **NSubstitute** — mocking (no Moq)
- **FluentAssertions** — assertions
- Naming: `MethodName_Scenario_ExpectedResult`
- Arrange/Act/Assert pattern

## Technology Stack

| Component | Package |
|-----------|---------|
| Runtime | .NET 10 |
| LLM Abstraction | Microsoft.Extensions.AI |
| CQRS + Saga | Wolverine |
| Validation | FluentValidation |
| Error Handling | FluentResults |
| Database | EF Core + SQLite |
| Vector Store | sqlite-vec (fallback: brute-force) |
| PDF | PdfPig |
| Images | SkiaSharp |
| DOCX | DocumentFormat.OpenXml |
| Console UI | Terminal.Gui v2 |
| Logging | Serilog |
| Testing | xUnit, NSubstitute, FluentAssertions |

## DO NOT

- Reference LLM provider-specific packages outside Infrastructure
- Use string interpolation in log messages
- Return `void` or raw `Task` from methods that can fail — use `Result<T>`
- Add MediatR — we use Wolverine
- Add Entity Framework migrations to Domain or Application
- Use `IQueryable` outside repository/data classes
