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

