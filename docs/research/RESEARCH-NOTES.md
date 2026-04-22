# File Sentinel — Research Notes

**Date:** 2026-04-12

---

## 1. Library Evaluation

### 1.1 LLM Abstraction — Microsoft.Extensions.AI

| Aspect | Details |
|--------|---------|
| **Package** | `Microsoft.Extensions.AI.Abstractions` + `Microsoft.Extensions.AI` |
| **Interfaces** | `IChatClient`, `IEmbeddingGenerator<TInput, TEmbedding>` |
| **Providers** | OllamaSharp, OpenAI SDK, Azure.AI.OpenAI all implement `IChatClient` natively |
| **Decision** | Use as the core abstraction layer. Wrap in `ILlmService` for app-level concerns (GPU gate, retry, Result<T>) |

**Key insight**: OllamaSharp 5.x natively implements `IChatClient` — no adapter needed. You register it directly:
```csharp
builder.Services.AddOllamaSharpChatClient(new Uri("http://localhost:11434"), "qwen3:4b");
```
Then inject `IChatClient` anywhere. Our `ILlmService` wraps this with GPU gate and structured error handling.

### 1.2 Vector Store — sqlite-vec vs Alternatives

| Library | Pros | Cons | Decision |
|---------|------|------|----------|
| **sqlite-vec** | Native SQLite extension, single-file DB, C ABI, supports float[] and int8 quantization | Native binary per platform, relatively new | ✅ **Selected** |
| **Qdrant** | Full vector DB, rich filtering, well-documented | Requires separate server process, overkill for local use | ❌ Too heavy |
| **Chroma** | Python-native, simple API | Python dependency, not .NET native | ❌ Wrong ecosystem |
| **Milvus** | Enterprise-grade, distributed | Way too heavy for single-user desktop | ❌ Overkill |
| **FAISS** | Facebook's proven library, fast | C++ bindings, complex build, no .NET wrapper | ❌ Build complexity |
| **Brute-force** | Zero dependencies, simple | O(n) scan, slow at scale | ✅ **Fallback** |

**Fallback strategy**: If sqlite-vec native binary isn't available on the platform, fall back to brute-force cosine similarity scan. For <10K documents this is fast enough (<100ms).

### 1.3 Console UI — Terminal.Gui v2 vs Spectre.Console

| Library | Pros | Cons | Decision |
|---------|------|------|----------|
| **Terminal.Gui v2** | Full GUI framework, windows, tabs, scrolling, input, layout managers | Learning curve, some API churn between v1/v2 | ✅ **Primary** |
| **Spectre.Console** | Beautiful output, great prompts, live rendering | Not a full GUI — lacks persistent layout, tabs, windows | ✅ **Wizard only (optional)** |

**Decision**: Terminal.Gui for the main application (persistent tabbed interface). Spectre.Console can optionally be used for the initial wizard if Terminal.Gui's wizard class is insufficient.

### 1.4 PDF Extraction — PdfPig vs Alternatives

| Library | Pros | Cons | Decision |
|---------|------|------|----------|
| **PdfPig** | Pure .NET, no native deps, good text extraction, page layout | No OCR (scanned PDFs need vision model) | ✅ **Selected** |
| **iText7** | Feature-rich, mature | AGPL license (commercial use requires license) | ❌ License |
| **PdfSharp** | Established | Primarily for PDF creation, weak text extraction | ❌ Wrong focus |
| **Docnet** | Fast, native | Native C library dependency | ❌ Portability |

**OCR strategy**: For scanned PDFs where PdfPig extracts no text, route to the vision LLM model (same as image processing). This avoids a separate Tesseract dependency.

### 1.5 Image Processing — SkiaSharp

| Aspect | Details |
|--------|---------|
| **Package** | `SkiaSharp` + platform-specific NativeAssets |
| **Use case** | Resize images before sending to vision LLM (reduce token cost) |
| **Target resolution** | Max 1024x1024 |
| **Supported formats** | PNG, JPEG, BMP, WEBP, GIF |
| **Decision** | ✅ Selected — cross-platform, minimal deps, proven |

### 1.6 DOCX Extraction — DocumentFormat.OpenXml

| Aspect | Details |
|--------|---------|
| **Package** | `DocumentFormat.OpenXml` |
| **Use case** | Extract text with heading/table structure from DOCX files |
| **Approach** | Iterate paragraphs, preserve heading levels, detect tables |
| **Decision** | ✅ Selected — official Microsoft SDK, pure .NET |

### 1.7 LlamaSharp — Embedded LLM

| Aspect | Details |
|--------|---------|
| **Package** | `LlamaSharp` + backend package (`LlamaSharp.Backend.Cuda12` or `LlamaSharp.Backend.Cpu`) |
| **Model format** | GGUF (quantized models from Hugging Face) |
| **Vision support** | Limited — depends on the GGUF model having vision capabilities |
| **GPU** | CUDA 12, Metal (macOS), Vulkan (experimental) |
| **Decision** | ✅ Selected for embedded mode — no external server needed |

**Key design decision**: LlamaSharp provider includes a `ModelDownloadService` that downloads GGUF models from Hugging Face on first run. This means non-technical users don't need to install Ollama.

---

## 2. Architecture Decisions Specific to File Sentinel

### 2.1 Why Not IGOR's Multi-Agent Pipeline?

IGOR uses a multi-agent pipeline with Blackboard pattern (ADR-014): Orchestrator → Specialists → Historian → Response Agent. This is designed for complex, multi-turn conversation tasks.

File Sentinel has a **simpler, linear processing pipeline**: Detect → Extract → Classify → Extract Structured → Store. The Wolverine Saga pattern (ADR-006) is a better fit because:
- Each file follows a predictable sequence of steps
- We need compensation (undo) on failure
- State machine maps naturally to file processing status
- No multi-agent negotiation needed

### 2.2 Why Wolverine Saga Instead of MediatR Pipeline?

| Aspect | MediatR | Wolverine |
|--------|---------|-----------|
| Pipeline | Behaviors (middleware) | Saga state machine |
| Error handling | Manual | Built-in compensation |
| Async | Manual background dispatch | Built-in message scheduling |
| State | Manual persistence | Saga state auto-persisted |
| Message ordering | Not guaranteed | Guaranteed within saga |

Wolverine Saga gives us **free compensation** (file cleanup on failure), **persistent state** (resume after crash), and **message ordering** (steps execute in sequence).

### 2.3 Why Not a Separate Microservice Per File Type?

Single process design benefits:
- **Simpler deployment** — one executable, no orchestration
- **Shared GPU gate** — all LLM calls through one semaphore
- **Single database** — no distributed transactions
- **Offline-first** — everything runs locally

The skill system provides extensibility without process boundaries.

### 2.4 Configuration Storage

Two-tier configuration:
1. **`appsettings.json`** — defaults, committed to repo
2. **`appsettings.user.json`** — user overrides, created by wizard, gitignored

The wizard writes to `appsettings.user.json`. The `ConfigurationBuilder` merges them with user config taking precedence.

---

## 3. Embedding Model Selection

### Recommended Models

| Provider | Embedding Model | Dimensions | Quality | Speed |
|----------|----------------|------------|---------|-------|
| **Ollama** | `nomic-embed-text` | 768 | Good | Fast |
| **Ollama** | `mxbai-embed-large` | 1024 | Better | Moderate |
| **OpenAI** | `text-embedding-3-small` | 1536 | Very Good | API latency |
| **LlamaSharp** | `nomic-embed-text` (GGUF) | 768 | Good | Fast (GPU) |

**Default recommendation**: `nomic-embed-text` via Ollama — 768 dimensions, fast, good quality for document retrieval. The sqlite-vec schema is configured for 768 dimensions by default but can be adjusted.

---

## 4. Model Recommendations for Processing

### Text Processing (Classification, Extraction)

| Model | Parameters | RAM | Quality | Speed | Notes |
|-------|-----------|-----|---------|-------|-------|
| `qwen3:4b` | 4B | ~4GB VRAM | Good | Fast | **Recommended default** |
| `qwen3:8b` | 8B | ~6GB VRAM | Better | Moderate | If GPU headroom |
| `llama3.1:8b` | 8B | ~6GB VRAM | Good | Moderate | Alternative |
| `phi4-mini` | 3.8B | ~3GB VRAM | Good | Fast | Smaller GPUs |

### Vision Processing (Receipts, Photos)

| Model | Parameters | RAM | Quality | Speed | Notes |
|-------|-----------|-----|---------|-------|-------|
| `qwen3-vl:2b-instruct` | 2B | ~3GB VRAM | Good for OCR | Fast | **Recommended** |
| `llava:7b` | 7B | ~5GB VRAM | Better | Slower | More detailed descriptions |
| `moondream:latest` | 1.8B | ~2GB VRAM | Basic | Very fast | Minimal GPU |

### Configuration Strategy

```json
{
  "Llm": {
    "UseSeparateModels": true,
    "TextModel": "qwen3:4b",
    "VisionModel": "qwen3-vl:2b-instruct", 
    "EmbeddingModel": "nomic-embed-text"
  }
}
```

Most users with a 6GB+ GPU can run the text and vision model separately. Users with 4GB GPU should use a single model that supports both (e.g., `qwen3-vl:2b-instruct` for everything).

---

## 5. Prior Art & Inspiration

| Project | What We Take | What We Skip |
|---------|-------------|-------------|
| **IGOR (our project)** | Vertical slice structure, FluentResults pattern, Wolverine usage, Options pattern, Serilog setup | Multi-agent pipeline, Blackboard, SignalR, MAUI |
| **Paperless-ngx** | Document tagging, folder watching, searchable archive | Python/Django stack, Docker dependency, complex deployment |
| **Doctr** | OCR approach | Python-only |
| **FileSentinel name** | Original concept — "watching" files and "ruling" on them | N/A |

---

## 6. Open Questions / TODOs

- [ ] Benchmark sqlite-vec vs brute-force at 1K, 5K, 10K documents
- [ ] Test LlamaSharp vision model support with GGUF models
- [ ] Evaluate `qwen3-vl` vs `llava` for receipt OCR accuracy
- [ ] Design the user correction → learning pipeline (how corrections improve future classification)
- [ ] Determine if `DocumentFormat.OpenXml` handles XLSX/PPTX or if separate packages needed
- [ ] Plan for future XLSX support (structured data extraction from spreadsheets)
- [ ] Consider adding audio file support (transcription via Whisper) in Phase 4
