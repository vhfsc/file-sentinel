# README Review Pass — 2026-04-26

## Scope

This pass reviews the current documentation against the repository state without applying broad README cleanup yet.
The goal is to preserve a concrete mismatch list for a later documentation-fix pass.

## Findings

### 1. Root README still describes the project as planning-stage

- `README.md` still says `Status: Planning (First Draft)`.
- The same file still presents older positioning language around the stack and product maturity.
- This is now misleading because the repository contains a working persisted Wolverine saga, service mode, RAG chat, tests, and runtime configuration.

### 2. Root README overstates current runtime provider posture

- `README.md` still presents the project as broadly provider-agnostic and highlights OpenAI-compatible and LlamaSharp options as active-facing capabilities.
- The code still contains those paths, but the currently configured and actively supported runtime is effectively Ollama-first.
- Future cleanup should distinguish between `implemented in code`, `configurable`, and `currently supported in the default runtime`.

### 3. `src/README.md` project structure is stale

- The project structure section no longer matches the real folder layout in `src/`.
- `FileSentinel.Application` is described with folders like `Interfaces/` and `Processing/` that do not match the current structure.
- The runtime architecture has shifted toward persisted saga orchestration and step handlers, but the README structure summary still reflects older organization.

### 4. `src/README.md` configuration summary is partially outdated

- The README still summarizes the `Llm` section with simplified names that do not match the current options surface.
- Current code uses names like `OllamaUrl`, `OpenAiUrl`, `OpenAiApiKey`, `KeepFilesInPlace`, `AutoStartOnLaunch`, and `ConversationTargetLookbackTurns`.
- Future cleanup should align the README examples and key lists to `FileSentinel.Application/Configuration/Options.cs`.

### 5. `src/README.md` contains stale migration-release residue

- The `RowVersion` upgrade note reads like a temporary release note rather than current evergreen documentation.
- It should either be removed or moved into a versioned migration/history section.

### 6. `docs/PROJECT-PLAN.md` no longer matches the actual solution shape

- The plan still references `FileSentinel.Worker`, `ConsoleOrchestrator`, and split `Unit/` and `Integration/` test project folders that do not exist in the current solution.
- This is acceptable as historical planning material, but it should be marked clearly as aspirational or updated to avoid being read as the live structure.

### 7. `docs/architecture/BACKGROUND-SERVICE.md` still describes an older service-host design

- The document references `FileProcessingWorker`, `ConsoleOrchestrator`, and `FileSentinel.Worker` examples that do not reflect the current runtime shape.
- The live runtime uses the persisted Wolverine saga plus the current watcher/pipeline/service host arrangement instead.

### 8. `docs/architecture/ARCHITECTURE.md` configuration schema is outdated

- The documented JSON schema includes older names such as `Url`, `ApiKey`, `MoveProcessedFiles`, `DeleteSourceAfterProcessing`, `FileExtensions`, `ExpectedDocumentTypes`, and `UnknownFileStrategy`.
- The current option model is materially different.
- This is the highest-risk architecture doc drift because it can mislead configuration changes.

## Recommended Cleanup Order

1. Fix `src/README.md` first because it is the most likely contributor-facing entry point.
2. Fix the root `README.md` next so project status and provider support claims match reality.
3. Rework `docs/architecture/ARCHITECTURE.md` configuration examples against the current options model.
4. Reclassify or update `docs/PROJECT-PLAN.md` and `docs/architecture/BACKGROUND-SERVICE.md` so planning material is clearly separated from live architecture.

## Notes For The Next Pass

- Prefer `current runtime` language over `future architecture` language.
- Distinguish `implemented`, `default-configured`, and `supported/tested`.
- Keep file references and commands aligned to the actual solution tree under `src/`.
- Re-check service install docs after README cleanup so command examples stay consistent.