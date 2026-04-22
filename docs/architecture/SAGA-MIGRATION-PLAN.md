# Wolverine Saga Migration Plan

## Goal
This migration is now implemented. The watcher publishes `FileDetectedEvent`, Wolverine persists `FileProcessingSaga`, and step handlers reuse `FileProcessingPipeline` for the actual document-processing work.

## Current State vs Historical Target
**Current State:** `FileProcessingSaga : Wolverine.Saga` persists durable orchestration state in SQLite, while `FileProcessingPipeline` exposes stepwise operations for Detection, Extraction, Classification, Structured Extraction, and Storage.
**Historical Target:** Earlier drafts described a generic `Saga<FileProcessingState>` model and a fully synchronous watcher path. Those notes are now historical and should not be treated as the implementation contract.

## Implemented Components
1. **Persisted Saga State**: `FileProcessingSaga` now stores durable orchestration state in `SagaStates`.
2. **Granular Commands/Events**: Detection, Extraction, Classification, Structured Extraction, Storage, and failure flow now use explicit commands/events.
3. **Granular Handlers**: Step handlers bridge persisted saga state to `FileProcessingPipeline` step methods.
4. **Watcher Integration**: `FileWatcherService` publishes `FileDetectedEvent` instead of invoking the full pipeline inline.
5. **SQLite Durability**: Wolverine now uses `WolverineFx.Sqlite` for durable message storage alongside the EF Core SQLite application database.
6. **Tests**: Focused saga-state tests now validate the persisted step flow and duplicate-failure path.