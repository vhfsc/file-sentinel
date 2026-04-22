# File Sentinel

> AI-powered local file organization, classification, and RAG chat — runs entirely on your machine.

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0-purple" alt=".NET 10" />
  <img src="https://img.shields.io/badge/LLM-Ollama-blue" alt="Ollama" />
  <img src="https://img.shields.io/badge/UI-Terminal.Gui-green" alt="Terminal.Gui" />
  <img src="https://img.shields.io/badge/DB-SQLite-orange" alt="SQLite" />
  <img src="https://img.shields.io/badge/License-MIT-yellow" alt="MIT" />
</p>

Drop files into a watched folder. File Sentinel classifies them, extracts structured data using AI skills, stores everything in SQLite + vector databases, and lets you chat with your documents through a RAG-powered interface.

**Privacy-first:** No cloud APIs required. Runs with local LLMs via [Ollama](https://ollama.com).

---

## Features

- **Smart Classification** — AI reads document content to determine type (Bill, Invoice, Resume, Recipe, etc.)
- **Structured Extraction** — Extracts key fields (amounts, dates, names, entities) into structured JSON
- **Skill System** — Modular `.md` skill files define extraction rules per document type
- **Auto-Learning** — Automatically creates new skills when it encounters unknown document types
- **RAG Chat** — Ask questions about your processed files using natural language
- **TUI Dashboard** — Full terminal UI with real-time processing stats, file browser, and chat
- **Keep-in-Place Mode** — Process files without moving them from their original location
- **Per-Skill Control** — Enable/disable individual skills from the settings panel
- **Vision Support** — OCR and image analysis via vision models (photos, scanned PDFs)
- **Cross-Platform** — Runs on Windows, Linux, macOS; deployable as a background service

---

## Architecture

```mermaid
graph TB
    subgraph Input
        FS[File System Watcher]
        WF[Watch Folder]
    end

    subgraph Processing Pipeline
        DET[File Type Detection]
        EXT[Content Extraction]
        CLS[Document Classification]
        SKL[Skill-Based Extraction]
        EMB[RAG Embedding]
        ORG[File Organization]
    end

    subgraph AI Layer
        OLL[Ollama LLM]
        TXT[Text Model]
        VIS[Vision Model]
        EMM[Embedding Model]
    end

    subgraph Storage
        SQL[(SQLite DB)]
        VEC[(Vector DB)]
        SKF[Skill Files .md]
    end

    subgraph User Interface
        TUI[Terminal UI Dashboard]
        CHAT[RAG Chat]
        SET[Settings & Skills]
    end

    WF -->|new file| FS
    FS --> DET
    DET --> EXT
    EXT --> CLS
    CLS -->|skill lookup| SKL
    SKL --> EMB
    EMB --> ORG

    CLS --> OLL
    SKL --> OLL
    OLL --> TXT
    OLL --> VIS
    OLL --> EMM

    SKL -->|read| SKF
    EMB -->|store| SQL
    EMB -->|embed| VEC

    TUI --> CHAT
    TUI --> SET
    CHAT -->|query| SQL
    CHAT -->|search| VEC
    SET -->|configure| SKF

    style OLL fill:#4a90d9,color:#fff
    style SQL fill:#e8a838,color:#000
    style VEC fill:#e8a838,color:#000
    style TUI fill:#50c878,color:#000
```

### Processing Pipeline Flow

```mermaid
sequenceDiagram
    participant W as File Watcher
    participant P as Pipeline
    participant D as Detector
    participant E as Extractor
    participant C as Classifier
    participant S as Skill Registry
    participant L as LLM (Ollama)
    participant DB as SQLite + Vector

    W->>P: New file detected
    P->>D: Detect file type (PDF/Image/DOCX/TXT)
    D-->>P: FileCategory + MimeType

    P->>E: Extract content
    Note over E: PDF→text, Image→OCR, DOCX→paragraphs

    P->>C: Classify document
    C->>S: Get loaded skill descriptions
    S-->>C: Dynamic categories from skills
    C->>L: Classify with content analysis
    L-->>C: {type: "Bill", confidence: 0.95}

    P->>S: Get skill for document type
    S-->>P: bill-processor.md instructions

    P->>L: Extract structured data (with skill)
    L-->>P: {entity: "EDP", total: "27.76", ...}

    P->>DB: Store file + structured data
    P->>DB: Generate & store embeddings

    alt New document type (no skill)
        P->>S: Auto-create skill from extraction
        Note over S: LLM generates detailed skill<br/>based on extracted data
    end

    alt KeepFilesInPlace = false
        P->>P: Move to organized folder
    end
```

### Skill System

```mermaid
graph LR
    subgraph Skill Lifecycle
        LOAD[Load .md files<br/>from skills/]
        REG[Register in<br/>Type Map]
        CLASS[Dynamic<br/>Classifier]
        PROC[Processing<br/>Pipeline]
        LEARN[Auto-Learn<br/>New Types]
        SAVE[Save New<br/>Skill .md]
    end

    LOAD --> REG
    REG --> CLASS
    CLASS --> PROC
    PROC -->|unknown type| LEARN
    LEARN --> SAVE
    SAVE --> REG

    style LEARN fill:#ff9800,color:#000
```

Skills are Markdown files with YAML frontmatter:

```yaml
---
name: bill-processor
description: Extracts structured data from utility bills
documentTypes:
  - Bill
version: 20260419
---

## CLASSIFICATION HINTS
- Account numbers, billing periods, consumption data
- Utility provider logos and formatting

## REQUIRED FIELDS
- **entity_name**: Company/provider name
- **total_amount**: Billing amount (numeric)
- **currency**: Currency code (EUR, USD)
- **due_date**: Payment due date (ISO format)

## EXTRACTION EXAMPLES
```json
{"entity_name": "EDP", "total_amount": "27.76", "currency": "EUR"}
```

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Ollama](https://ollama.com) with models pulled:
  ```bash
  ollama pull qwen3:4b-instruct      # text model
  ollama pull qwen3-vl:2b-instruct   # vision model (optional)
  ollama pull nomic-embed-text        # embedding model
  ```

### Build & Run

```bash
# Clone and build
git clone <repo-url>
cd file-sentinel/src
dotnet build

# Run (first launch opens setup wizard)
dotnet run --project FileSentinel.Console

# Or run as background service
dotnet run --project FileSentinel.Console -- --service

# Test RAG queries from command line
dotnet run --project FileSentinel.Console -- --test-rag
dotnet run --project FileSentinel.Console -- --test-rag --query "what bills do I have?"
```

Interactive mode can auto-start if you enable the `AutoStartOnLaunch` option in the setup wizard or the Settings tab; otherwise the watcher stays idle until you choose `Start Watching`. Service mode still auto-starts from the saved watcher configuration.

### First Run

1. The setup wizard guides you through:
   - Selecting a watch folder
  - Choosing whether files stay in place or move to processed/failed folders
  - Choosing whether subfolders are included
  - Naming the processed and failed folders when move mode is enabled
   - Configuring Ollama connection (URL, models)
   - Testing the connection
2. Finish setup and open the main UI
3. Review or adjust settings if needed
4. Use `Start Watching` in Settings when you are ready to begin processing
5. Switch to Chat tab to query your documents

---

## Project Structure

```
FileSentinel.sln
├── FileSentinel.Console/        # TUI app, views, entry point
│   ├── Views/                   # Terminal.Gui views (Dashboard, Chat, Settings, etc.)
│   ├── skills/                  # Skill definition files (.md)
│   ├── data/                    # SQLite databases (auto-created)
│   ├── logs/                    # Serilog log files
│   └── Program.cs              # Host builder, DI, startup
│
├── FileSentinel.Application/    # Business logic, interfaces, DTOs
│   ├── Configuration/           # Options classes (LlmOptions, WatcherOptions, etc.)
│   ├── Interfaces/              # ISkillRegistry, ILlmService, IVectorStore, etc.
│   ├── Processing/              # Pipeline state, messages
│   └── Queries/                 # Repository query contracts
│
├── FileSentinel.Infrastructure/ # Implementations
│   ├── Data/                    # EF Core DbContext, migrations, repository
│   ├── Llm/                     # Ollama provider, LLM abstraction
│   ├── Processing/              # Pipeline, watcher, extractors, chunking
│   ├── Rag/                     # RAG query handler, vector search
│   ├── Skills/                  # FileSkillRegistry, LearningService
│   └── VectorStore/             # SQLite-based vector store
│
├── FileSentinel.Domain/         # Entities, enums, domain model
└── FileSentinel.Tests/          # xUnit tests
```

---

## Configuration

All settings are in `appsettings.json` (auto-generated by wizard or editable):

| Section | Key Settings |
|---------|-------------|
| `Llm` | Provider, OllamaUrl, TextModel, VisionModel, EmbeddingModel |
| `Watcher` | SourceFolder, KeepFilesInPlace, IncludeSubdirectories, ProcessedFolder, FailedFolder, AllowedExtensions |
| `Processing` | SkillsDirectory, DisabledSkills, MinClassificationConfidence |
| `Rag` | MaxRetrievedDocuments, MinSimilarityScore, ChatTemperature |
| `Storage` | DatabasePath, VectorDatabasePath |

### Key Settings

```json
{
  "Watcher": {
    "SourceFolder": "D:\\my-documents",
    "KeepFilesInPlace": true,
    "IncludeSubdirectories": false,
    "ProcessedFolder": "_processed",
    "FailedFolder": "_failed"
  },
  "Processing": {
    "SkillsDirectory": "./skills",
    "DisabledSkills": ["recipe-extractor"],
    "MinClassificationConfidence": 0.6
  }
}
```

### Upgrade Note

- `ProcessedFiles` now includes a `RowVersion` column for optimistic concurrency on metadata edits.
- Startup runs EF Core migrations automatically. To apply the schema change manually, run:

```bash
dotnet ef database update --project FileSentinel.Infrastructure --startup-project FileSentinel.Console
```

---

## RAG Chat

The chat interface supports:

- **Natural language queries**: "What bills do I have from EDP?"
- **File targeting**: `@file:invoice.pdf` to query a specific file
- **Tag filtering**: `#bill` to filter by document tags
- **Follow-up questions**: Context is maintained across conversation turns

---

## Skills

### Built-in Skills

| Skill | Document Types | Description |
|-------|---------------|-------------|
| `bill-processor` | Bill | Utility bills (electricity, water, gas, internet) |
| `invoice-processor` | Invoice | Commercial invoices, purchase orders |
| `resume-processor` | Resume | CVs, resumes with work experience |
| `contract-processor` | Contract | Legal contracts, agreements |
| `faq-extractor` | FAQ | Q&A documents, manuals with questions |
| `recipe-extractor` | Recipe | Cooking recipes, food preparation |
| `report-processor` | Report | Business reports, analytics |
| `financial-processor` | Financial | Financial documents, statements |
| `medical-processor` | Medical | Medical records, prescriptions |
| `technical-processor` | Technical | Technical papers, specifications |

### Auto-Learning

When File Sentinel encounters a document type it doesn't have a skill for, it:

1. Classifies the document using content analysis
2. Extracts structured data with a generic prompt
3. **Automatically generates a detailed skill** from the extraction results
4. Registers the new skill for future documents of the same type

### Creating Custom Skills

Create a `.md` file in the `skills/` directory with YAML frontmatter:

```markdown
---
name: my-custom-processor
description: Processes my custom document type
documentTypes:
  - MyCustomType
---

## CLASSIFICATION HINTS
Describe what makes this document type unique...

## REQUIRED FIELDS
- **field_name**: Description of the field

## EXTRACTION EXAMPLES
```json
{"field_name": "example value"}
```

---

## Deployment

### As a Windows Service

```bash
dotnet publish -c Release -o publish
# Install as service
sc create FileSentinel binPath="C:\path\to\publish\FileSentinel.Console.exe --service"
sc start FileSentinel
```

### As a Linux systemd Service

```bash
dotnet publish -c Release -o /opt/filesentinel
# Copy and enable service file
sudo cp file-sentinel.service /etc/systemd/system/
sudo systemctl enable file-sentinel
sudo systemctl start file-sentinel
```

---

## Tech Stack

| Component | Technology |
|-----------|-----------|
| Runtime | .NET 10 |
| LLM | Ollama (local), Microsoft.Extensions.AI |
| Database | SQLite + EF Core |
| Vector Store | SQLite-based (custom) |
| UI | Terminal.Gui 1.19 |
| Logging | Serilog (file + console) |
| Testing | xUnit, FluentAssertions, NSubstitute |
| PDF | PdfPig |
| DOCX | DocumentFormat.OpenXml |
| Spreadsheets | ClosedXML |

---

## Contributing

1. Fork the repository
2. Create a feature branch
3. Follow existing code patterns (vertical slices, Result pattern, skill files)
4. Add tests for new functionality
5. Submit a pull request

### Development Tips

- Skills are hot-reloaded — edit `.md` files and changes take effect on next file processing
- Use `--test-rag` mode to quickly test RAG queries without the TUI
- Check `logs/` for detailed processing pipeline logs
- The `_versions/` subfolder in skills keeps backups before auto-updates

---

## License

MIT
