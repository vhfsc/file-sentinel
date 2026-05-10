# Docs vs Implementation Drift — 2026-05-05

## Scope

This note captures the current gap between the live implementation and the repository documentation after the recent pipeline, TUI, and image-processing changes.

It is not a full documentation rewrite. It is the working backlog for the next documentation cleanup pass.

See also: `README-REVIEW-PASS-2026-04-26.md` for the earlier README-focused review.

## Areas That Are Currently Aligned

### 1. Persisted pipeline flow

`docs/architecture/FILE-PROCESSING-PIPELINE.md` is broadly aligned with the current runtime:
- persisted Wolverine saga orchestration,
- `PreferredDocumentType` reuse during explicit reprocess,
- centralized failed-folder movement decisions,
- `KeepFilesInPlace=true` suppressing failure moves.

### 2. TUI skill editor behavior

`docs/architecture/TUI-DESIGN.md` is broadly aligned with the current TUI behavior:
- guided and advanced skill editor entry points,
- structured-vision mode selection,
- token/context budget visibility,
- load/save error handling instead of crashing the app.

### 3. Image structured extraction architecture

`docs/architecture/IMAGE-STRUCTURED-VISION-WORKFLOW.md` is mostly aligned with the current implementation:
- image-only structured extraction path,
- `structured-vision: off|prefer|force`,
- row-sliced manual-labor extraction,
- normalization and completeness checks before acceptance.

It does, however, miss one of the newest fallback details listed below.

## Confirmed Drift

### 1. Root `README.md` still understates the current runtime

The root README still reads too much like a planning-stage document.

Current implementation reality:
- working console/TUI runtime,
- service mode,
- persisted Wolverine saga orchestration,
- RAG chat and retrieval features,
- active test suite,
- Ollama-first default runtime posture.

What to do:
- rewrite the status and runtime overview sections,
- separate `implemented`, `configurable`, and `default-supported` provider claims.

### 2. `src/README.md` no longer matches the real solution structure or configuration surface

The project structure and config summary are stale relative to the actual code layout and options model.

Current implementation reality:
- the live solution shape differs from the older README tree,
- the current options surface lives in `FileSentinel.Application/Configuration/Options.cs`,
- explicit settings such as `KeepFilesInPlace`, `AutoStartOnLaunch`, and current LLM/provider option names are not reflected cleanly.

What to do:
- rebuild the `src/` structure section from the live repo,
- regenerate config examples from `Options.cs` instead of older prose.

### 3. `docs/architecture/ARCHITECTURE.md` still contains stale configuration and runtime examples

This remains the highest-risk architecture drift because it can mislead implementation and configuration changes.

Current implementation reality:
- current option names differ materially from the older schema shown in the doc,
- the runtime is centered on `FileWatcherService`, `WatcherRuntimeState`, `FileProcessingPipeline`, and the persisted Wolverine saga,
- several older examples still describe a previous host/worker shape.

What to do:
- rewrite the configuration sections from `Options.cs`,
- replace outdated host-model examples with the current service + watcher + saga flow.

### 4. `docs/architecture/BACKGROUND-SERVICE.md` and `docs/PROJECT-PLAN.md` are still partly historical but not labeled strongly enough

These files still contain older solution-shape references such as worker/orchestrator examples that no longer describe the live codebase.

Current implementation reality:
- the runtime is `FileSentinel.Console` plus hosted/background services,
- there is one main `FileSentinel.Tests` project rather than the older split examples,
- some plan content is still useful as history, but it should not read as the current architecture.

What to do:
- either refresh these documents,
- or mark them clearly as historical/aspirational planning material.

### 5. `docs/architecture/IMAGE-STRUCTURED-VISION-WORKFLOW.md` is missing the newest manual-labor fallback detail

The document mostly matches the current implementation, but it is now one step behind the actual fallback order.

Current implementation reality:
1. manual-labor row-sliced extraction is attempted first when the skill expects `manual_labor_hours`,
2. if a stable table grid is not detected, a deterministic OCR row-block fallback now runs for simple/manual handwritten tables,
3. only after that does the generic image structured-extraction path continue when the skill mode allows it,
4. placeholder example responses and manual-labor completeness checks are used to reduce example-copy hallucinations.

What to do:
- append the OCR row-block fallback to the workflow doc,
- document the anti-hallucination guardrails explicitly.

### 6. Reprocess semantics are still not documented clearly enough in user-facing docs

Current implementation reality:
- when a user explicitly corrects a document type to one that already maps to a skill and then reprocesses,
- the runtime reuses `PreferredDocumentType`,
- classification can be skipped for that reprocess,
- canonical existing types do not trigger unnecessary new skill versions.

What to do:
- add a short `reprocess behavior` note to the root README or `src/README.md`,
- include the user-visible consequence in TUI help text or operator docs.

## What We Should Do Next

1. Update `README.md` so project status, runtime shape, and provider posture match the code.
2. Rebuild `src/README.md` from the live solution tree and the current option model.
3. Refresh `docs/architecture/ARCHITECTURE.md` from `Options.cs` and the current watcher/saga runtime.
4. Update `docs/architecture/IMAGE-STRUCTURED-VISION-WORKFLOW.md` with the OCR row-block fallback and hallucination guards.
5. Mark `docs/PROJECT-PLAN.md` and `docs/architecture/BACKGROUND-SERVICE.md` as historical if they are not updated in the same pass.

## Evidence Used For This Pass

- Existing review note: `docs/README-REVIEW-PASS-2026-04-26.md`
- Current architecture docs and recent implementation work in the processing pipeline and TUI
- Runtime validation of `unnamed3.jpg` on 2026-05-05 with explicit `PreferredDocumentType=Technical`

That runtime validation confirmed that the current implementation now:
- honors the forced technical reprocess path,
- uses the manual-labor OCR row-block fallback when stable grid detection fails,
- returns `TASK A` / `TASK B` rows and grounded numeric values,
- returns `project_number: null` instead of hallucinating a value from the skill examples.