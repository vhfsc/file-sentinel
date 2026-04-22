# File Sentinel — AI-Powered File Organization & RAG System

> An intelligent file processing agent that watches a folder, classifies documents, extracts structured information, and provides a RAG-powered chat interface for querying your processed files.

**Status:** 📋 Planning (First Draft)  
**Date:** 2026-04-12  
**Tech Stack:** C# .NET 10, SQLite, Microsoft.Extensions.AI, Terminal.Gui, cross-platform  

---

## Vision

Drop any file — a PDF invoice, a photo of a grocery receipt, a text recipe, a DOCX whitepaper, an image of your kid at the park — into a watched folder. File Sentinel identifies the file type, loads the appropriate processing skill, extracts structured data, tags and classifies it, stores everything in SQL + vector databases, and lets you query it all through a conversational RAG interface.

**Think:** Google NotebookLM meets a local-first, privacy-respecting file butler that runs entirely on your machine.

---

## Table of Contents

| Document | Description |
|----------|-------------|
| [PROJECT-PLAN.md](docs/PROJECT-PLAN.md) | Master project plan with phases, milestones, features |
| [ARCHITECTURE.md](docs/architecture/ARCHITECTURE.md) | System architecture, component design, data flow |
| [LLM-ABSTRACTION.md](docs/architecture/LLM-ABSTRACTION.md) | Provider-agnostic LLM layer (OpenAI/Ollama/LlamaSharp) |
| [FILE-PROCESSING-PIPELINE.md](docs/architecture/FILE-PROCESSING-PIPELINE.md) | Wolverine saga for file processing workflow |
| [SKILLS-CATALOG.md](docs/skills/SKILLS-CATALOG.md) | All processing skills (PDF, Image, DOCX, TXT, etc.) |
| [RAG-SYSTEM.md](docs/architecture/RAG-SYSTEM.md) | SQL + Vector storage, retrieval, and chat |
| [TUI-DESIGN.md](docs/architecture/TUI-DESIGN.md) | Terminal.Gui interactive console design |
| [BACKGROUND-SERVICE.md](docs/architecture/BACKGROUND-SERVICE.md) | Windows/Linux service for folder watching |
| [RESEARCH-NOTES.md](docs/research/RESEARCH-NOTES.md) | Library evaluation, prior art from sample projects |

---

## Key Differentiators from IGOR

| Aspect | IGOR | File Sentinel |
|--------|------|---------------|
| **LLM Backend** | OllamaSharp direct dependency | Provider-agnostic via Microsoft.Extensions.AI |
| **LLM Options** | Ollama only | OpenAI-compatible, Ollama, LlamaSharp (with model download) |
| **Focus** | General personal agent | Single-purpose: file processing + RAG |
| **Input** | Mobile capture + TUI chat | Folder watching + console management |
| **Processing** | Two-table unprocessed→processed | Wolverine Saga per-file with skill routing |
| **RAG** | Basic query with keyword + embedding | Full RAG with SQL + vector + tagging + shortcodes |
| **Deployment** | API server + mobile app | Console app + optional background service |
| **Target User** | Technical user | Non-technical end user (wizard setup, LlamaSharp option) |

---

## Quick Start (MVP)

```bash
# Build
dotnet build src/FileSentinel.sln

# Run wizard
dotnet run --project src/FileSentinel.Console

# Or run as background service
dotnet run --project src/FileSentinel.Console -- --service
```

---

## Architecture Standards Applied

| ADR | How Applied |
|-----|-------------|
| [ADR-001](../../Architecture_Standards/ADR-001-backend-vertical-slice-architecture.md) | Vertical slice features, CQRS with Wolverine |
| [ADR-002](../../Architecture_Standards/ADR-002-result-pattern-fluentresults.md) | `Result<T>` everywhere, no exception flow control |
| [ADR-006](../../Architecture_Standards/ADR-006-wolverine-saga-pattern.md) | File Processing Saga (detect → extract → classify → store) |
| [ADR-007](../../Architecture_Standards/ADR-007-structured-logging-serilog.md) | Serilog structured logging with correlation IDs |
| [ADR-014](../../Architecture_Standards/ADR-014-ai-agent-multi-agent-pipeline.md) | Multi-agent pipeline for complex document analysis |
| [ADR-015](../../Architecture_Standards/ADR-015-ai-skills-standard.md) | SKILL.md for each file type processor |
| [ADR-016](../../Architecture_Standards/ADR-016-ai-memory-architecture.md) | Episode database for processed file history |
| [ADR-017](../../Architecture_Standards/ADR-017-ai-integration-ollama-mcp-gpu.md) | GPU gate, model management, graceful degradation |
| [ADR-018](../../Architecture_Standards/ADR-018-testing-standards.md) | xUnit + NSubstitute + FluentAssertions |
| [ADR-023](../../Architecture_Standards/ADR-023-configuration-options-pattern.md) | `IOptions<T>` with validation for all config |
