# File Sentinel — Development Log

> This document tracks all development sessions, user requests, and changes made to the project.  
> Each session is recorded chronologically with the requests made, problems diagnosed, and solutions implemented.

---

## Session 1 — Project Inception
**Date:** 2026-04-12

### Requests
1. Create a comprehensive project plan for File Sentinel
2. Design the architecture (Clean Architecture, vertical slice)
3. Define the processing pipeline for files

### Changes Made
- Created `docs/PROJECT-PLAN.md` — master project plan with phased delivery
- Created `docs/architecture/ARCHITECTURE.md` — system architecture overview
- Created `docs/architecture/FILE-PROCESSING-PIPELINE.md` — 7-step pipeline design
- Created `docs/architecture/LLM-ABSTRACTION.md` — LLM provider abstraction layer
- Created `docs/architecture/RAG-SYSTEM.md` — vector search and RAG design
- Created `docs/architecture/TUI-DESIGN.md` — Terminal.Gui interface design
- Created `docs/architecture/BACKGROUND-SERVICE.md` — file watcher service design
- Established project structure: Domain, Application, Infrastructure, Console, Tests

---

## Session 2 — Foundation Implementation
**Date:** 2026-04-12

### Requests
1. Implement the core domain models
2. Set up the solution structure with all projects
3. Implement basic file processing pipeline

### Changes Made
- Created .NET 10 solution with 5 projects
- Implemented domain models: `ProcessedFile`, `DocumentTag`, `ProcessingStatus`
- Implemented application interfaces: `ILlmService`, `IProcessedFileRepository`, `IEmbeddingService`
- Implemented infrastructure: SQLite via EF Core, content extractors (Text, PDF, Docx, Image)
- Implemented `FileProcessingPipeline` with 7-step processing
- Set up Serilog structured logging

---

## Session 3 — LLM Integration & TUI
**Date:** 2026-04-12

### Requests
1. Implement LLM provider integration (Ollama, OpenAI, LlamaSharp)
2. Build the Terminal.Gui interface with dashboard
3. Implement the first-time setup wizard

### Changes Made
- Implemented `LlmProviderFactory` with Ollama, OpenAI, LlamaSharp support
- Implemented `MeaiLlmService` using Microsoft.Extensions.AI abstractions
- Built TUI with `DashboardView`, `FileBrowserView`, `ChatView`
- Implemented setup wizard for first-time configuration
- Added FluentResults for Result pattern throughout

---

## Session 4 — RAG & Vector Search
**Date:** 2026-04-13

### Requests
1. Implement vector storage and similarity search
2. Build conversational RAG chat
3. Add skill-based document processing

### Changes Made
- Implemented `SqliteVectorStore` with cosine similarity search
- Built RAG pipeline: embed documents → store vectors → query with context
- Implemented `SkillRegistry` with YAML-based skill definitions
- Created default skills for common document types (Invoice, Receipt, Bill, etc.)
- Implemented `ChatView` with RAG-powered document queries

---

## Session 5 — Testing & Refinement
**Date:** 2026-04-13

### Requests
1. Comprehensive test suite
2. Fix edge cases in processing pipeline
3. Add spreadsheet support

### Changes Made
- Created 80+ unit tests covering all layers
- Implemented `SpreadsheetContentExtractor` for Excel files
- Fixed JSON deserialization edge cases in `GenerateJsonAsync`
- Added `SmartChunkingService` for intelligent text splitting
- Improved error handling throughout the pipeline

---

## Session 6 — File Watcher & Background Processing
**Date:** 2026-04-13

### Requests
1. Implement real-time file watching
2. Background processing queue
3. Duplicate detection

### Changes Made
- Implemented `FileWatcherService` with configurable watch paths
- Built background processing with `IHostedService`
- Added content-hash-based duplicate detection
- Implemented processing queue with concurrent file handling
- Added real-time dashboard updates via polling

---

## Session 7 — Major Refactoring
**Date:** 2026-04-14

### Requests
1. Make DocumentType dynamic instead of enum
2. Improve the learning system
3. Add EF Core migrations support
4. Various bug fixes

### Changes Made
- Refactored `DocumentType` from enum to dynamic string-based system
- Added `WellKnownDocumentTypes` for standard types
- Implemented EF Core migrations for SQLite
- Enhanced `LearningService` with correction tracking
- Fixed multiple serialization issues
- Improved `FileProcessingPipeline` robustness
- Total: 113 tests passing, 0 errors, 0 warnings

---

## Session 8 — PDF/Image Fix, Detail View, Documentation
**Date:** 2026-04-14

### Requests
1. **PDF Processing Diagnosis**: "Use this file as a sample... understand why it's failing... check logs" — User provided a Portuguese water bill PDF (Águas de Gondomar, FT 20230/00383210, €24.70)
2. **Image Processing Fix**: "Images processing was working ok now it's failing, check logs and fix it"
3. **Prompt/Context Care**: "We need to be careful with prompts and context size" — reference to test(8) and igor project research on token management
4. **Full File Detail View**: "I was looking into having a full view page for when we navigate into the details of a file instead of the popup so we can do an extensive change that will trigger the learning and skill improvement... should be able to tag the file... see the summary, the JSON, full extraction... skill creation/update so a user can define what goes in there"
5. **Documentation Tracking**: "Every request I do we should save it to a documentation file"

### Root Causes Diagnosed

#### PDF Structured Extraction Failure
- **Symptom**: PDF text extraction works (10K-13K chars), classification works (99% Bill), but structured extraction fails
- **Root Cause**: Extracted text contains barcode/encoded data patterns (e.g., `AHEEEHAPMCMLMEANAHLMFDEDBBIBEPILEKEKNKLFGKENBFPFAKPKPIKBKENKCLPGKPKPKAFPFNELPPA`) that confuse the LLM
- **LLM Response**: Returns `{"error": "Invalid input..."}` instead of structured extraction

#### Image Processing Failure
- **Symptom**: Vision model calls fail or timeout
- **Root Cause 1**: OllamaSharp stream corruption — `IAsyncEnumerable<ChatResponseStream> did not yield an item with Done=true`
- **Root Cause 2**: Default HttpClient timeout of 100 seconds too short for vision models (qwen3-vl:2b-instruct)

#### LLM JSON Response Issues
- Model sometimes returns `{"error": "..."}` which deserializes but is useless
- Model returns conversational Portuguese text instead of JSON for fallback summaries
- Model adds trailing `}}` or other JSON artifacts

### Changes Made

#### Fix 1 — PDF Barcode Noise Stripping
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - Enhanced `CleanExtractedText()` (made `internal static` for testability):
    - Strip barcode patterns: 30+ uppercase letter sequences (`[A-Z]{30,}`) → `[BARCODE_DATA]`
    - Strip hex strings: 40+ alphanumeric sequences (`[A-Z0-9]{40,}`) → `[REF_CODE]`
    - Strip gibberish: Mixed-case sequences with vowel ratio < 15% → `[ENCODED_DATA]`
    - Collapse multiple placeholder markers into single `[ENCODED_DATA_REMOVED]`
    - Collapse excessive whitespace (4+ newlines → 3, 10+ spaces → 3)
- **File**: `FileSentinel.Infrastructure/Processing/Extractors/ContentExtractors.cs`
  - Enhanced `CleanPdfText()` in `PdfContentExtractor` with matching barcode/noise patterns

#### Fix 2 — Ollama Vision Timeout
- **File**: `FileSentinel.Infrastructure/Llm/LlmProviderFactory.cs`
  - `CreateOllamaClients()` now creates `OllamaApiClient` with custom `HttpClient`:
    - Text client: 300 second timeout
    - Vision client: 600 second timeout

#### Fix 3 — Vision Retry Logic
- **File**: `FileSentinel.Infrastructure/Llm/MeaiLlmService.cs`
  - Rewrote `GenerateWithVisionAsync()` with retry loop:
    - Retries up to 2 times for transient stream corruption errors
    - Catches messages containing "Done=true" or "stream"
    - Progressive backoff: 1s, 2s delays between retries

#### Fix 4 — Structured Extraction Prompt Improvement
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - Rewrote `ExtractStructuredAsync()` prompt:
    - Instructs LLM to ignore OCR artifacts and garbled data
    - Instructs to respond in the same language as the document
    - Explicitly states: "NEVER return an error message"
  - Added retry logic: retries with shorter 3000-char text if first attempt returns empty/error
  - Added detection of `{"error": ...}` responses as failed extraction

#### Fix 5 — Fallback Summary Prompt
- Updated `GenerateFallbackSummaryAsync()` prompt:
  - Instructs to ignore OCR artifacts
  - Respond in document language
  - No emojis or markdown formatting

---

## Session 9 — UX Improvements, Embedding Optimization, Vision Fix
**Date:** 2026-04-13

### Requests
1. Chat autocomplete for `@file:` and `#tag` — show suggestions as user types
2. Embedding performance fix — GPU running 20+ minutes, only embed summary not full extraction
3. Show full extraction text in FileDetailView — was showing placeholder
4. Bill vs Invoice classification confusion — similar documents getting different types
5. Guided skill editing — AI-assisted skill modification instead of raw file editing
6. Image processing regression fix — adopt Igor's direct HTTP approach for vision
7. Add comprehensive tests for skills, classification, and embedding
8. Update development log

### Changes Made

#### Feature 1 — Chat Autocomplete (`@file:` and `#tag`)
- **File**: `FileSentinel.Console/Views/ChatView.cs`
  - New fields `_fileNames`, `_tagNames` for cached autocomplete data
  - `DetectAutocompleteTrigger()` — scans backward from cursor for `@file:` or `#` patterns
  - `ShowAutocompleteSuggestions()` — popup ListView for multi-match, auto-inserts for single
  - `LoadAutocompleteCacheAsync()` — populates cache from repository
  - KeyPress handler triggers on Space/Tab after `@file:` or `#` pattern

#### Feature 2 — Embedding Optimization (Summary Only)
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - Rewrote `EmbedForRagAsync()` — single embedding per file using compact summary document
  - Builds: file metadata + summary + structured JSON fields as text lines + tags
  - **Result**: GPU usage reduced from 20+ minutes to seconds per file

#### Fix 3 — Show FullExtraction in FileDetailView
- **File**: `FileSentinel.Console/Views/FileDetailView.cs`
  - Extraction tab now shows actual `_file.FullExtraction` (was showing placeholder text)

#### Fix 4 — Bill vs Invoice Classification
- **File**: `FileProcessingPipeline.cs` — Added "KEY DISTINCTION" section to classification prompt
- **Files**: `bill-processor.md`, `invoice-processor.md`, `document-classifier.md` — Added service_type field, NIF/tax IDs, organization hints, explicit Bill vs Invoice distinction

#### Feature 5 — Guided Skill Editing (AI-Assisted)
- **File**: `FileSentinel.Console/Views/FileDetailView.cs`
  - "Edit Skill" button: Guided (AI-assisted) / Advanced (raw editing) choice
  - `ShowGuidedSkillEditor()` — user describes changes, LLM generates updated skill, preview before save
  - Extracted `ResolveSkillName()` and `CreateSkillTemplate()` helpers

#### Fix 6 — Image Processing (Direct HTTP to Ollama)
- **File**: `FileSentinel.Infrastructure/Llm/MeaiLlmService.cs`
  - `GenerateWithVisionAsync()` now uses direct HTTP POST to `/api/chat` with `stream: false`, `think: false`
  - Matches Igor/VIGOR proven approach — bypasses OllamaSharp streaming corruption
  - Falls back to Microsoft.Extensions.AI for non-Ollama providers

---

## Session 10 — Code Review & Bug Fixes
**Date:** 2026-07-13

### Requests
1. Comprehensive code review of the entire codebase
2. Fix all identified bugs in priority order
3. Add unit tests for fixes
4. Document changes in development log
5. Suggest future features

### Code Review — 4 Major Bugs Identified

| # | Bug | Severity | Root Cause |
|---|-----|----------|------------|
| 1 | JSON extraction produces empty `Json` field | Critical | Skill "Output Format" conflicts with pipeline's nested JSON requirement; `StructuredResult.Json` deserializes as `Undefined` for flat responses |
| 2 | Vision model hallucinates/loops on images | High | No `num_predict` limit or `repeat_penalty` in Ollama options; overly permissive prompt |
| 3 | Chat autocomplete swallows Space key | Medium | Space/Tab triggers are unintuitive; Space trigger fires on every keystroke |
| 4 | Settings "View Skills" is just a MessageBox | Low | Missing skill browser/editor from settings view |

### Changes Made

#### Fix 1 — JSON Extraction (Critical)
- **Root cause**: Skill files said "Return a JSON object with the above fields" which caused LLMs to return flat JSON instead of nesting inside a `"json"` key. `StructuredResult.Json` deserialized as `Undefined`.
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - `StructuredResult`: Added `[JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData` to capture overflow fields
  - Step 4 (`ExtractStructuredAsync`): Added fallback — when `Json.ValueKind == Undefined` and `ExtensionData` has content, rebuilds `Json` from extension data
  - System prompt rewritten with CRITICAL instruction, EXAMPLE format showing `"json": {...}` nesting, and clarification that skill Output Format describes what goes INSIDE the json key
- **Files**: All 9 skill files (`skills/*.md`)
  - Changed Output Format from "Return a JSON object with the above fields" to "The fields above should be extracted into the \"json\" key of the response"

#### Fix 2 — Image Hallucination / Vision Loop (High)
- **Root cause**: No generation limits or repetition penalties in Ollama vision requests; prompt encouraged open-ended extraction.
- **File**: `FileSentinel.Infrastructure/Llm/MeaiLlmService.cs`
  - `GenerateVisionDirectHttpAsync`: Added `num_predict = 4096`, `repeat_penalty = 1.5f`, `repeat_last_n = 128`, `top_p = 0.9f` to Ollama options
  - Added `TruncateRepetition()` call after think-tag stripping as post-processing safety net
  - New method `TruncateRepetition(string text, int maxConsecutiveRepeats = 3)`: Detects repeating patterns of period 1–3 lines, keeps first 3 occurrences, inserts `[... repetitive content truncated ...]`
- **File**: `FileSentinel.Infrastructure/Processing/Extractors/ContentExtractors.cs`
  - `ImageContentExtractor.ExtractAsync`: Prompt rewritten with anti-repetition rules ("Extract each piece of text ONCE", "Stop immediately once all visible content has been extracted")
  - Added warning log when vision output exceeds 8000 chars

#### Fix 3 — Chat Autocomplete UX (Medium)
- **File**: `FileSentinel.Console/Views/ChatView.cs`
  - Replaced Space/Tab triggers with: **Ctrl+Space** (explicit trigger) and **Tab** (contextual — only fires inside `@file:` or `#` prefix)
  - Added `_inputField.TextChanged` event handler showing live status hints with matching count
  - Welcome message updated: "Press Tab or Ctrl+Space to autocomplete file/tag names"

#### Fix 4 — Settings Skill Browser & Editor (Low)
- **File**: `FileSentinel.Console/Views/SettingsView.cs`
  - "View Skills" button renamed to "Browse & Edit Skills"
  - `ShowSkillBrowser()`: Full dialog with ListView + preview panel, double-click/Enter opens editor
  - `ShowGuidedSkillEditorFromSettings()`: AI-powered skill modification
  - `ShowAdvancedSkillEditorFromSettings()`: Raw text editor
  - `SaveSkillContent()`: Shared save logic

### Tests Added
- **`StructuredResultExtensionDataTests`** (4 tests):
  - `FlatLlmResponse_CapturedInExtensionData` — flat JSON fields captured via `[JsonExtensionData]`
  - `FlatLlmResponse_RebuildJsonFromExtensionData` — pipeline rebuild logic produces valid `JsonElement`
  - `NestedJsonResponse_PreservedCorrectly` — correctly nested responses not double-wrapped
  - `EmptyResponse_NoExtensionData` — empty response handled gracefully
- **`VisionRepetitionTruncationTests`** (5 tests):
  - `DetectsAndTruncatesSingleLineRepetition` — 50x repeated line truncated to ≤3
  - `DetectsAndTruncatesPairRepetition` — alternating A/B pair pattern detected and truncated
  - `PreservesNormalText` — normal multi-line text passes through unchanged
  - `ShortText_PassedThrough` — text < 500 chars bypasses detection
  - `EmptyText_PassedThrough` — null/empty input passed through

### Test Results
- **Total**: 148 tests, **0 failed**, **148 passed**
- Pre-existing warning: CS8602 in `SpreadsheetContentExtractor.cs` line 71 (nullable dereference)
  - 15-minute timeout, 2 retries, strips `<think>` blocks
- **File**: `LlmProviderFactory.cs` — passes OllamaUrl and VisionModel to MeaiLlmService

#### Tests — Skill Loading, Classification, and Embedding
- **File**: `FileSentinel.Tests/SkillTests.cs` (NEW — 20 tests)
  - `SkillRegistryTests`: load, save, case-insensitive lookup, invalid YAML graceful skip
  - `ClassificationTests`: Bill/Invoice type mapping, separate skill routing
  - `EmbeddingOptimizationTests`: single embedding call verification
  - `SkillContentTests`: service_type field, organize_by hint, NOT utility bills clarification

### Build Status
- **Errors**: 0 | **Warnings**: 0 | **Tests**: 139 passed (up from 119)

#### Fix 6 — Full File Detail View
- **File**: `FileSentinel.Console/Views/FileDetailView.cs` (NEW)
  - Full-screen Terminal.Gui Dialog replacing popup MessageBox
  - **Left Panel**: File metadata display, editable Document Type field, editable Tags (comma-separated), "Add Tag" button
  - **Right Panel**: TabView with 3 tabs:
    - Summary tab — editable TextView showing file summary
    - JSON Data tab — editable TextView with pretty-printed structured JSON
    - Extraction tab — placeholder for raw extracted text
  - **Bottom Buttons**: Save Changes, Reprocess, Edit Skill, Close
  - **Save Changes**: Updates file record, records corrections for learning, triggers `LearnFromSuccessfulProcessingAsync` and `LearnFromCorrectionsAsync`
  - **Edit Skill**: Opens skill file editor Dialog — loads skill content via `ISkillRegistry`, editable TextView for skill markdown, creates template for new skills, saves via `SaveSkillAsync()`
- **File**: `FileSentinel.Console/Views/DashboardView.cs`
  - Replaced `ShowFileDetail()` popup with `new FileDetailView(_services, file).Show()`
- **File**: `FileSentinel.Console/Views/FileBrowserView.cs`
  - Replaced `OnFileSelected()` popup with `new FileDetailView(_services, file).Show()`

#### Fix 7 — Tests & Build Quality
- Added `InternalsVisibleTo` for `FileSentinel.Tests` in Infrastructure project
- Added 6 new tests for `CleanExtractedText`:
  - `Should_Strip_Barcode_Sequences`
  - `Should_Strip_Long_Hex_Strings`
  - `Should_Strip_Low_Vowel_Ratio_Gibberish`
  - `Should_Collapse_Multiple_Barcode_Markers`
  - `Should_Preserve_Normal_Text`
  - `Should_Collapse_Excessive_Whitespace`
- **Build**: 0 errors, 0 warnings
- **Tests**: 119 passing (up from 113)

#### Fix 8 — Development Log
- Created `docs/DEVELOPMENT-LOG.md` — this file, tracking all sessions and requests

### Suggested Future Features

Based on the full codebase review, these features would add the most value:

#### Priority 1 — Reliability & Quality
1. **Retry with exponential backoff for LLM calls** — Currently a single retry with flat delay. Network/GPU hiccups cause complete pipeline failure.
2. **Structured result confidence scoring** — LLM should output a `confidence` field (0–1) per extracted field. Low-confidence fields get flagged for human review in the TUI.
3. **Pipeline metrics dashboard** — Track success/failure rates, average processing time per step, LLM token usage. Display as a new TUI tab.

#### Priority 2 — User Experience
4. **Batch reprocessing** — "Reprocess all files matching tag/date/status" from the file list view. Currently only single-file reprocess exists.
5. **Export to CSV/JSON** — Export file metadata + structured fields for external analysis. Useful for financial reconciliation (bills, invoices).
6. **Keyboard shortcuts help panel** — F1 overlay showing all available shortcuts per view.

#### Priority 3 — Intelligence
7. **Duplicate detection** — Use embedding similarity to flag likely duplicate documents (e.g., same invoice scanned twice). Threshold configurable in settings.
8. **Auto-skill creation from examples** — User drops 3–5 similar files, LLM generates a new skill by analyzing common patterns. Reduces manual skill authoring.
9. **Cross-document linking** — Detect references between documents (e.g., invoice references a contract number). Build a relationship graph.

#### Priority 4 — Infrastructure
10. **Multi-provider LLM support** — Add OpenAI/Azure OpenAI as alternatives to Ollama. The `Microsoft.Extensions.AI` abstraction is already in place; needs provider registration in settings.
11. **Scheduled processing** — Cron-style scheduling for watched folders (e.g., process new files every hour). Currently only background watcher or manual trigger.

---

## Session 13 — Chat Retrieval Reliability
**Date:** 2026-04-15

### Requests
1. Investigate why chat missed CV education/course details that were clearly present in extracted JSON
2. Retrace the current RAG/search pipeline and identify whether the miss was retrieval, context assembly, or prompting
3. Improve chat usability for follow-up questions and document-focused conversations
4. Assess whether the chat system prompt should be user-tweakable from the app

### Findings
- The failure was primarily **retrieval**, not extraction quality:
  - Follow-up chat turns did **not** carry forward the previously targeted file/tag context
  - SQL search only matched filename, summary, and tags — it ignored `StructuredDataJson`, `FullExtraction`, `DocumentType`, and `PrimaryTag`
  - `@file:` parsing broke for filenames with spaces, which directly affected the CV file `T. Informática.docx`
  - Vector embeddings were built from summary + shallow JSON serialization, which made nested arrays like `education[]` less retrievable than they should be
- The system prompt already instructed the model to inspect arrays carefully, so prompt wording was not the primary root cause

### Changes Made

#### Fix 1 — Stronger Repository Search
- **File**: `FileSentinel.Infrastructure/Data/ProcessedFileRepository.cs`
- Replaced simplistic EF `WhereSearch()` usage with ranked in-memory retrieval over completed files
- Search now scores matches across:
  - `OriginalFileName`
  - `OriginalFilePath`
  - `DocumentType`
  - `PrimaryTag`
  - `Summary`
  - `StructuredDataJson`
  - `FullExtraction`
  - all tag names
- Result: exact phrases from resume JSON/full text (e.g. `Recepcionista de Hotel`) now resolve reliably

#### Fix 2 — Follow-Up Queries Keep Document Focus
- **File**: `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`
- Added conversation target inference: if the current turn has no explicit `@file:` or `#tag`, recent user directives are carried forward for follow-up questions
- Added retrieval query enrichment for short follow-up turns using recent user messages
- Result: sequences like `@file:T. Informática.docx` → `what education does he have?` → `any more courses?` stay scoped to the resume instead of drifting to generic retrieval

#### Fix 3 — `@file:` Parsing for Names With Spaces
- **Files**: `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`, `FileSentinel.Console/Views/ChatView.cs`
- `ParseQueryDirectives()` now supports:
  - `@file:invoice.pdf`
  - `@file:"T. Informática.docx"`
  - `@file:T. Informática.docx`
- Chat autocomplete now inserts quoted filenames when the selected file contains spaces

#### Fix 4 — Better Source Visibility in Chat
- **Files**: `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`, `FileSentinel.Console/Views/ChatView.cs`
- Chat responses now return distinct source file names, not just a raw source count
- UI now shows a `Files:` line under the answer so retrieval mistakes are visible to the user immediately

#### Fix 5 — Better RAG Embedding Content
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
- Structured JSON is now flattened recursively into searchable `path: value` lines before embedding
- This improves semantic retrieval for nested arrays such as `education[]`, `experience[]`, `skills[]`, `line_items[]`

#### Fix 6 — Lower-Temperature Chat + Prompt Customization
- **Files**: `FileSentinel.Application/Configuration/Options.cs`, `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`, `FileSentinel.Console/Views/SettingsView.cs`, `FileSentinel.Console/appsettings.json`
- Added `Rag.ChatTemperature` (default `0.2`) to reduce omission/drift in factual Q&A
- Added `Rag.SystemPromptAddendum` and a new `Edit Chat Prompt` action in Settings so extra chat instructions can be adjusted without code changes

### Logging Improvements
- **File**: `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`
- RAG now logs:
  - query type
  - whether targets were inferred from history
  - targeted files/tags
  - distinct retrieved source files
- This makes future chat failures diagnosable from logs instead of guesswork

### Testing
- Added regression tests for:
  - follow-up queries inheriting file focus
  - `@file:` parsing with filenames containing spaces
  - repository search matching `StructuredDataJson`
  - repository search matching `FullExtraction`
  - source file reporting in chat responses
  - custom prompt addendum injection
- **Result**: 219 tests passing, 0 failing
- **Build**: succeeds; one pre-existing warning remains in `SpreadsheetContentExtractor.cs`

### Outcome
- CV/resume conversations are now much more robust without switching to full-document embeddings for everything
- Summary + structured JSON is sufficient in many cases **if retrieval is allowed to search it properly and follow-up turns keep the same document scope**
- Full extraction remains stored and searchable for precision fallback, but the primary fix was retrieval quality, not bigger prompts

---

## Session 12 — Bug Fixes, Optimization & Testing
**Date:** 2026-07-15

### Requests
1. Fix missing EF migration (app crashes on startup with `PendingModelChangesWarning`)
2. Fix `#` tag autocomplete filtering bug — older tags disappear from autocomplete
3. Review and optimize code quality across key files
4. Create comprehensive tests for Session 11 features
5. Suggest audio/video processing features
6. Build, run, verify everything works
7. Document everything

### Bug Fixes

#### Fix 1 — Missing EF Migration
- **Problem**: Session 11 added 5 new columns (`ConfidenceDataJson`, `DuplicateOfId`, `DuplicateSimilarity`, `IsDuplicate`, `RelatedDocumentsJson`) but never ran `dotnet ef migrations add`, causing a fatal `PendingModelChangesWarning` on startup.
- **Solution**: Installed `dotnet-ef` tool v10.0.6; ran `dotnet ef migrations add Session11Features`
- **Files Created**: `Migrations/20260415210606_Session11Features.cs` + Designer + Snapshot update
- **Columns Added**: `ConfidenceDataJson` (TEXT, default "{}"), `DuplicateOfId` (TEXT nullable), `DuplicateSimilarity` (REAL, default 0.0), `IsDuplicate` (INTEGER, default false), `RelatedDocumentsJson` (TEXT, default "[]")
- **Index Added**: `IX_ProcessedFiles_IsDuplicate`

#### Fix 2 — Tag Autocomplete Bug
- **Problem**: `ChatView.LoadAutocompleteCacheAsync()` used `stats.TopTags.Keys` which is limited to top 10 tags via `.Take(10)` in `GetStatsAsync()`. Older tags vanished from `#` autocomplete.
- **Solution**: Added `GetAllTagNamesAsync()` to `IProcessedFileRepository` and `ProcessedFileRepository` — returns ALL distinct tag names. Updated `ChatView` and `TagExplorerView` to use it.
- **Files Modified**: `IProcessedFileRepository.cs`, `ProcessedFileRepository.cs`, `ChatView.cs`, `TagExplorerView.cs`

#### Fix 3 — HttpClient Leak in MeaiLlmService
- **Problem**: `GenerateVisionDirectHttpAsync()` created a new `HttpClient` per call with `using var httpClient = new HttpClient()`. Under load, this causes socket exhaustion.
- **Solution**: Made `_visionHttpClient` a `private static readonly HttpClient` field. Also moved `base64Image` computation outside the retry loop.
- **File Modified**: `MeaiLlmService.cs`

#### Fix 4 — SettingsView Save Path
- **Problem**: `File.WriteAllText("appsettings.json", json)` used a relative path, which writes to the current working directory instead of the application directory.
- **Solution**: Changed to `Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json")`
- **File Modified**: `SettingsView.cs`

#### Fix 5 — FileWatcherService Thread Safety
- **Problem**: `_forceReprocess` `HashSet<string>` accessed from multiple threads without synchronization — race condition between `EnqueueForReprocessing()` (UI thread) and `ProcessFileInScopeAsync()` (background thread).
- **Solution**: Wrapped all `_forceReprocess` access with `lock(_forceReprocess)` in both methods.
- **File Modified**: `FileWatcherService.cs`

### Code Quality Review
A sub-agent performed a thorough review across 7 key files, identifying 99 issues:
- **12 BUGS**: SqliteVectorStore brute-force search, HttpClient leak (fixed), race condition (fixed), SettingsView path (fixed)
- **25 PERFORMANCE**: base64Image recomputation in retry loop (fixed), SqliteVectorStore loading all vectors, ChatView string concatenation GC pressure
- **30 ROBUSTNESS**: Missing bounds checks, null reference risks
- **32 CODE QUALITY**: Magic numbers, inconsistent patterns

### Testing
- **File Created**: `Session12Tests.cs` — 53 new tests across 10 test classes
- **Test Classes**: RepositoryExtendedTests, DomainSession11Tests, TruncateRepetitionTests, RagDirectivesExtendedTests, DashboardStatsTests, PipelineMetricsExtendedTests, WellKnownDocumentTypesTests, ProcessingJobTests, SearchTests, FileCategoryExtendedTests
- **Coverage**: Repository methods (GetAllTagNames, GetByTag, Search, Stats), Domain properties (Confidence, Duplicate, RelatedDocuments, Corrections), TruncateRepetition edge cases, RAG directives, Pipeline metrics, WellKnownDocumentTypes constants
- **Added Package**: `Microsoft.EntityFrameworkCore.Sqlite` v10.0.5 to Tests project
- **Result**: 213 tests passing, 0 failing
- **Build**: 0 errors, 0 warnings

### Suggested Future Features — Audio & Video Processing

#### Priority 1 — Audio Processing (Practical Now)
1. **Audio Transcription via Whisper** — Use `whisper.cpp` (or Ollama's upcoming audio models) to transcribe `.mp3`, `.wav`, `.m4a`, `.flac`, `.ogg` files to text. Once transcribed, the existing text pipeline (classify → extract → embed → store) handles everything.
   - New `FileCategory.Audio` enum value
   - New `AudioContentExtractor` implementing `IContentExtractor`
   - Whisper.cpp via P/Invoke or subprocess, or a local Whisper REST API
   - Store transcript as `ExtractedText`, original audio path preserved
   - Tags: `#meeting`, `#voicenote`, `#podcast`, `#lecture`

2. **Audio Metadata Extraction** — Extract ID3 tags, duration, bitrate, sample rate from audio files using `TagLib#` NuGet. Populate structured fields without LLM.

#### Priority 2 — Video Processing (Moderate Effort)
3. **Video Frame Extraction + Vision Analysis** — Use `FFmpeg` to extract keyframes at intervals (e.g., 1 per 30s), then send each frame through the existing vision pipeline (`qwen3-vl`). Combine frame descriptions into a document summary.
   - New `FileCategory.Video` enum value
   - New `VideoContentExtractor` using FFmpeg subprocess
   - Keyframe extraction → batch vision analysis → merge descriptions
   - Supports: `.mp4`, `.avi`, `.mkv`, `.mov`, `.webm`

4. **Video Audio Track Transcription** — Extract audio track from video via FFmpeg, pipe through Whisper for transcription. Combined with keyframe analysis gives comprehensive video understanding.

#### Priority 3 — Advanced (Future)
5. **Speaker Diarization** — Identify different speakers in audio/video. Requires `pyannote.audio` or similar. Tags like `#2-speakers`, `#meeting-minutes`.
6. **Music vs Speech Detection** — Auto-classify audio as music, speech, or mixed. Skip music files from transcription pipeline.
7. **Video Scene Detection** — Detect scene changes for smarter keyframe extraction instead of fixed intervals.

#### Implementation Notes
- Audio is the easiest win: Whisper.cpp is mature, runs locally on CPU, ~1x realtime for small models
- Video requires FFmpeg as a system dependency — add detection in settings/startup
- Both audio and video produce text output, so the existing LLM classification + RAG pipeline works unchanged
- Estimated new code: ~200 lines per extractor, plus `FileCategory` enum additions and `FileTypeDetector` extension map updates

---

## Session 11 — Feature Implementation Sprint
**Date:** 2026-07-13

### Requests
1. Implement Priority 1 features: Retry with exponential backoff, Confidence scoring, Pipeline metrics dashboard
2. Implement Priority 2 features (skip #4): Export to CSV/JSON, Keyboard shortcuts F1 help
3. Implement Priority 3 features: Duplicate detection, Auto-skill creation from examples, Cross-document linking
4. Fix chat RAG quality — shallow answers despite rich structured data available

### Changes Made

#### Feature 1 — Retry with Exponential Backoff (Priority 1)
- **File**: `FileSentinel.Infrastructure/Llm/MeaiLlmService.cs`
  - Added `MaxRetries = 3` constant and `RetryDelaysMs = [1000, 3000, 8000]` array
  - `GenerateAsync()`: Wrapped in retry loop with `TaskCanceledException` handling and exponential backoff
  - `GenerateVisionDirectHttpAsync()`: Updated to use shared `MaxRetries` and `RetryDelaysMs` constants

#### Feature 2 — Confidence Scoring (Priority 1)
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - `ExtractStructuredAsync`: Added `_confidence` instruction to extraction prompt (field → 0.0-1.0 mapping)
  - After structured extraction: Extracts `_confidence` from JSON, stores in `state.ConfidenceDataJson`, removes from main JSON
  - `StoreAsync`: Persists `ConfidenceDataJson` to ProcessedFile
- **File**: `FileSentinel.Domain/Entities.cs` — Added `ConfidenceDataJson` property to `ProcessedFile`
- **File**: `FileSentinel.Application/Processing/FileProcessingState.cs` — Added `ConfidenceDataJson` field
- **File**: `FileSentinel.Infrastructure/Data/ApplicationDbContext.cs` — Added column config with default `"{}"`

#### Feature 3 — Pipeline Metrics Dashboard (Priority 1)
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - New classes: `PipelineMetrics` (thread-safe singleton), `PipelineRunMetric`, `PipelineMetricsSnapshot`
  - `PipelineMetrics.Record()`: Tracks success/failure counts, step timings, document type distribution
  - `PipelineMetrics.GetSnapshot()`: Returns aggregated metrics with averages, distributions, recent runs (last 20)
  - Added `StepTimings` dictionary to `FileProcessingState`, instrumented with `Stopwatch` for each pipeline step (Detect, Extract, Classify, Structured, Store, Embed)
  - Records metrics on both success and failure paths
- **File**: `FileSentinel.Console/Views/MetricsView.cs` (NEW)
  - Full ASCII-art dashboard: overview stats, step timing bars, type distribution, recent runs table
  - Implements `IRefreshable` for F5 refresh
- **File**: `FileSentinel.Console/Views/MainWindow.cs` — Added "Metrics" tab between Tags and Settings
- **File**: `FileSentinel.Infrastructure/ServiceRegistration.cs` — Registered `PipelineMetrics` as singleton

#### Feature 5 — Export to CSV/JSON (Priority 2)
- **File**: `FileSentinel.Console/Views/FileBrowserView.cs`
  - Added "Export" button to search bar
  - `ShowExportDialog()`: Format selection (JSON/CSV), save dialog, file extension enforcement
  - `ExportJson()`: Exports file metadata, structured data, confidence, tags
  - `ExportCsv()`: CSV with proper escaping (commas, quotes, newlines)
  - `EscapeCsv()`: RFC 4180-compliant CSV field escaping

#### Feature 6 — Keyboard Shortcuts F1 Help Panel (Priority 2)
- **File**: `FileSentinel.Console/Views/MainWindow.cs`
  - Replaced basic help MessageBox with comprehensive ASCII-art help panel
  - Shows shortcuts organized by scope: Global, Chat, Files, Settings, Metrics, File Detail Dialog

#### Feature 7 — Duplicate Detection (Priority 3)
- **File**: `FileSentinel.Domain/Entities.cs` — Added `IsDuplicate`, `DuplicateOfId`, `DuplicateSimilarity` fields
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - After embedding, runs similarity search (threshold ≥ 0.92) against existing vectors
  - Flags duplicates with similarity score and source document ID
  - Persists via `UpdateDuplicateInfoAsync`
- **File**: `FileSentinel.Application/Queries/IProcessedFileRepository.cs` — Added `UpdateDuplicateInfoAsync`
- **File**: `FileSentinel.Infrastructure/Data/ProcessedFileRepository.cs` — Implementation
- **File**: `FileSentinel.Console/Views/FileBrowserView.cs` — Shows `[DUP]` flag in file list
- **File**: `FileSentinel.Infrastructure/Data/ApplicationDbContext.cs` — Added `IsDuplicate` index

#### Feature 8 — Auto-Skill Creation from Examples (Priority 3)
- **File**: `FileSentinel.Infrastructure/Skills/LearningService.cs`
  - Added `GenerateSkillFromExamplesAsync()` to `ILearningService` interface
  - Implementation: Takes example files, analyzes field patterns, generates skill via LLM
  - Includes YAML frontmatter generation, field categorization (required/optional), think-tag stripping
- **File**: `FileSentinel.Console/Views/FileBrowserView.cs`
  - Added "Create Skill" button
  - `ShowCreateSkillDialog()`: Document type input, uses top 5 files as examples
  - `ShowSkillPreview()`: Editable preview dialog with save/discard, direct save via `ISkillRegistry`

#### Feature 9 — Cross-Document Linking (Priority 3)
- **File**: `FileSentinel.Domain/Entities.cs` — Added `RelatedDocumentsJson` field (default `"[]"`)
- **File**: `FileSentinel.Infrastructure/Processing/FileProcessingPipeline.cs`
  - `LinkRelatedDocumentsAsync()`: Extracts key identifiers (NIF, names, invoice numbers) from structured data
  - Searches for matching documents and creates bidirectional links (top 10)
  - Non-blocking: failures don't break the pipeline
- **File**: `FileSentinel.Console/Views/FileDetailView.cs` — Added "Related" tab showing linked documents and duplicate info
- **File**: `FileSentinel.Infrastructure/Data/ApplicationDbContext.cs` — Added `RelatedDocumentsJson` column config

#### Feature 10 — Chat RAG Quality Improvement
- **File**: `FileSentinel.Infrastructure/Rag/RagQueryHandler.cs`
  - `FormatFileContext()`: Now accepts `includeFullExtraction` parameter; for `@file:` and `#tag` targeted queries, includes truncated `FullExtraction` text (up to 3000 chars) alongside structured data
  - System prompt enhanced:
    - Rule 5: "When Structured Data contains ARRAYS (education, experience, skills, line_items), examine EVERY entry in detail"
    - Rule 12: "When Full Document Text is provided, use it alongside structured JSON for thorough answers"
  - Structured Data label changed to "Structured Data (JSON — examine ALL fields and nested arrays)" for clearer LLM instruction

### Tests Added
- **File**: `FileSentinel.Tests/FeatureTests.cs` (NEW — 12 tests)
  - `PipelineMetricsTests` (5 tests): Record success/failure, average duration, step averages, type distribution, recent run limits, empty metrics
  - `RagDirectivesTests` (3 tests): @file: and #tag extraction, multiple targets, no directives passthrough
  - `ExportCsvHelperTests` (4 tests): CSV escaping for commas, quotes, empty strings
- Existing test fix: `ChatTests.cs` line 494 — Updated assertion from `"Structured Data:"` to `"Structured Data (JSON"` to match new label
- All test constructors updated to pass `PipelineMetrics` instance

### Build Status
- **Errors**: 0 | **Warnings**: 0 | **Tests**: 160 passed (up from 148)

### Database Migration Required
New columns added to `ProcessedFile`:
- `ConfidenceDataJson` (string, default `"{}"`)
- `IsDuplicate` (bool)
- `DuplicateOfId` (Guid?)
- `DuplicateSimilarity` (double)
- `RelatedDocumentsJson` (string, default `"[]"`)

SQLite auto-migration via `db.Database.MigrateAsync()` in Program.cs. If using an existing database, may need to add an EF migration or recreate the database.

---

## Session 14 — RAG System Review & Optimization Planning
**Date:** 2026-04-16

### Requests
1. Comprehensive review of File Sentinel RAG system
2. Diagnose why `@file:` bill queries return wrong totals (79.53€ → fabricated 44.04€)
3. Plan RAG optimizations: parent-child chunks, re-ranking, internal search tags, query preprocessing
4. Create test scenarios for search quality validation
5. Plan architecture for hybrid search improvements

### Root Causes Diagnosed
- **Bill total fabrication** — When `@file:` is used, `FormatFileContext()` includes 16K chars of raw Portuguese bill text AFTER the structured JSON. The LLM's attention mechanism prioritizes the longer raw text, attempts to manually calculate totals from sub-invoices, and gets confused by the multi-bill structure (electricity 48.45€ + debit note 9.04€ + gas 20.98€ + audiovisual 1.06€). The correct `total_amount: 79.53€` is present in the JSON but gets overwhelmed.
- **No query-intent-aware retrieval** — The system uses fixed SQL/Vector weights regardless of whether the user is asking for a specific fact (should prioritize structured data) or a semantic summary (should prioritize embeddings).
- **No query preprocessing** — Queries like "how much is the bill in total" have ~50% noise words that degrade embedding quality.
- **No cross-language support** — Portuguese queries miss English-tagged documents and vice versa.
- **Flat chunking** — All documents chunked identically (2000 chars, 200 overlap) regardless of type. Bills, FAQs, resumes need different strategies.

### Changes Made
- **File**: `docs/RAG-OPTIMIZATION-PLAN.md` (NEW)
  - Comprehensive 7-phase optimization plan
  - Phase 1 (P0): Fix @file: context formatting — structured JSON first, raw text supplementary
  - Phase 2 (P1): Parent-child chunk pattern with DocumentChunk entity
  - Phase 3 (P1): Internal search tags for improved retrieval precision
  - Phase 4 (P1): Query preprocessing pipeline (noise removal, intent classification, expansion)
  - Phase 5 (P2): Re-ranking (heuristic + optional LLM-based)
  - Phase 6 (P2): Hybrid search optimization (field-aware SQL, adaptive weights, denormalized amounts)
  - Phase 7 (P2): Document structure optimization at ingestion (bill optimizer, FAQ chunker)
  - Implementation priority chart, file lists, configuration additions, success metrics

- **File**: `docs/RAG-TEST-SCENARIOS.md` (NEW)
  - 6 test categories: @file: targeted, semantic search, hybrid, FAQ, conversation, edge cases
  - 20+ concrete test scenarios with ground truth, expected behavior, validation criteria
  - Test fixture architecture for integration testing
  - Retrieval quality metrics (precision@K, cross-language recall)
  - CLI test runner design for iterative tuning
  - Data collection template for benchmark tracking

### Build Status
- No code changes — planning phase only

---

## Session 15 — RAG Optimization Implementation (All 7 Phases)
**Date:** 2026-04-16

### Requests
1. Implement ALL 7 phases of the RAG optimization plan (not just Phase 1)

### Changes Made

#### Domain Layer
- **File**: `Entities.cs` — Added `InternalSearchMetadataJson`, `ExtractedTotalAmount`, `ExtractedCurrency` to ProcessedFile. Added `DocumentChunk` entity with parent-child hierarchy.
- **File**: `Enums.cs` — Added `ChunkType` (Overview, StructuredData, Section, Paragraph, QAPair, LineItem) and `QueryIntent` (FactualLookup, ListItems, Summarize, Compare, Calculate, Explain, Search, Conversational).

#### Application Layer
- **File**: `Options.cs` — Added RAG options: `EnableQueryPreprocessing`, `EnableReRanking`, `ReRankTopN`, `EnableAdaptiveWeights`, `EnableInternalSearchTags`.
- **File**: `Rag/QueryPreprocessor.cs` (NEW) — Phase 4: Deterministic query preprocessing with intent classification, noise removal (EN+PT stop words), field hint extraction, direct JSON answer path, adaptive SQL/Vector weight calculation.

#### Infrastructure Layer — RAG
- **File**: `Rag/HeuristicReRanker.cs` (NEW) — Phase 5: Post-RRF heuristic re-ranking with term matching, document type alignment, tag matches, internal metadata scoring, recency boost.
- **File**: `Rag/InternalSearchTagGenerator.cs` (NEW) — Phase 3: Generates temporal tags, amount ranges, entity extraction, cross-language EN↔PT synonyms, content markers. Includes `FlattenForEmbedding()` for embedding enrichment.
- **File**: `Rag/DocumentChunkers.cs` (NEW) — Phase 2 + Phase 7: Hierarchical parent-child chunking with type-specific strategies: Bill chunker (structured data first, optimized bill text), Invoice chunker, FAQ chunker (Q&A pair detection), Generic chunker. Section splitting, natural break detection.
- **File**: `Rag/RagQueryHandler.cs` — Major rewrite integrating Phases 1, 4, 5, 6:
  - Phase 1: `FormatFileContext()` restructured — structured JSON displayed FIRST with ╔══╗ visual markers for factual queries; raw text capped at 6K chars for factual vs 16K for semantic; direct data hint injection.
  - Phase 4: Query preprocessing integration — `CleanQueryForEmbedding()` before embedding, `ClassifyIntent()` for query routing, `ExtractFieldHints()` + `TryDirectJsonAnswer()` for @file: targeted queries.
  - Phase 5: `HeuristicReRanker.ReRank()` called after RRF merge on SQL+Vector candidates.
  - Phase 6: Adaptive SQL/Vector weights based on intent via `GetAdaptiveWeights()`. 
  - System prompt enhanced with "PRIORITY FOR AMOUNTS" and "DIRECT DATA MATCH" sections.

#### Infrastructure Layer — Pipeline
- **File**: `Processing/FileProcessingPipeline.cs` — Phase 2+3+7 integration:
  - `StoreAsync()`: Generates internal search metadata via `InternalSearchTagGenerator.GenerateMetadataJson()`. Extracts `ExtractedTotalAmount`/`ExtractedCurrency` for denormalized search.
  - `EmbedForRagAsync()`: Rewritten to use `DocumentChunkers.CreateChunks()` for hierarchical embedding. Each chunk type (Overview, StructuredData, Section, QAPair) embedded with document identity prefix.

#### Infrastructure Layer — Data
- **File**: `Data/ApplicationDbContext.cs` — Added `DocumentChunks` DbSet with indexes on ParentFileId, ChunkType, IsEmbedded. Cascade delete from ProcessedFile, restrict on self-referencing ParentChunk.
- **File**: `Data/ProcessedFileRepository.cs` — Phase 6: Added `InternalSearchMetadataJson` scoring (weight 200/40) to `CalculateSearchScore()`.

### Architecture Decisions
- All new services (QueryPreprocessor, HeuristicReRanker, InternalSearchTagGenerator, DocumentChunkers) are **static classes** — no DI registration needed, pure functions.
- Backward compatible: existing vector entries still work (overview chunk ID matches file ID).
- All features gated behind `RagOptions` flags (EnableQueryPreprocessing, EnableReRanking, EnableAdaptiveWeights) — can be toggled via appsettings.json.

### Build Status
- Build: 0 errors, 1 pre-existing warning (SpreadsheetContentExtractor CS8602)
- Tests: 236/236 passed, 0 skipped

---

## Session 16 — Chat Focus Freeze, Review Notes, and Image Workflow Capture
**Date:** 2026-04-26

### Requests
1. Keep explicit chat file references frozen for the active chat and make them visible in the UI
2. Preserve the README/file-reference review findings in documentation for a later cleanup pass
3. Capture the image/table structured-vision workflow idea in architecture documentation

### Root Causes Diagnosed
- **Follow-up source drift in chat** — The backend can carry forward prior `@file:` targets, but that behavior is heuristic and bounded by conversation lookback rules. The TUI had no persistent focus state or visible reference bar, so users could not tell when file scope had been lost.
- **Documentation review findings were conversational only** — The README/architecture drift analysis was not yet recorded in a durable repo document.
- **Image/table extraction workflow idea was not documented** — The repo had no architectural note explaining the need for skill-directed, second-pass vision extraction for layout-sensitive images.

### Changes Made

#### Feature 1 — Frozen Chat Focus in the TUI
- **File**: `FileSentinel.Console/Views/ChatView.cs`
  - Added a persistent focus line below the chat transcript
  - Explicit `@file:` and `#tag` targets now become frozen chat focus for the current chat session
  - Follow-up queries without explicit targets now reuse the frozen focus automatically
  - Added `Clear Focus` UI action to return to generic retrieval without starting a new chat
  - Added `Recent context` display for generic searches so users can see which files the system most recently used

#### Documentation 1 — README Review Pass Record
- **File**: `docs/README-REVIEW-PASS-2026-04-26.md` (NEW)
  - Captures the current README/doc drift findings without mixing them into code changes
  - Lists concrete mismatches in the root README, `src/README.md`, and older architecture/planning docs
  - Includes a recommended cleanup order for a later documentation pass

#### Documentation 2 — Image Structured Vision Workflow
- **File**: `docs/architecture/IMAGE-STRUCTURED-VISION-WORKFLOW.md` (NEW)
  - Documents the problem where OCR text loses table geometry for image-first documents
  - Captures the proposed workflow: `image -> OCR/vision extract -> classify -> skill + original image via vision -> structured JSON`
  - Recommends a skill-body option instead of expanding YAML frontmatter
  - Records guardrails and future implementation notes

### Build Status
- `dotnet build src/FileSentinel.Console/FileSentinel.Console.csproj` succeeded
- 2 warnings remain outside this change slice:
  - `SpreadsheetContentExtractor.cs` CS8602
  - `FileWatcherService.cs` CS8602

---

<!-- TEMPLATE FOR FUTURE SESSIONS
## Session N — Title
**Date:** YYYY-MM-DD

### Requests
1. Request description

### Root Causes Diagnosed (if applicable)
- Symptom → Root Cause → Fix

### Changes Made
- **File**: `path/to/file.cs`
  - Description of changes

### Build Status
- Errors: X, Warnings: Y, Tests: Z passing
-->
