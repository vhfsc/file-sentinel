# Wolverine Saga Migration Plan

## Goal
Migrate the current \ProcessFileCommand\ linear processing pipeline into a distributed Wolverine Saga. This allows durable state, fault tolerance, retries, and compensations.

## Current State vs Future State
**Current State:** A single command (\ProcessFileCommand\) fires, calling a synchronous pipeline (\FileProcessingPipeline\) all at once.
**Future State:** A saga state machine (\FileProcessingSaga\) handles events, distributing tasks like Detection, Extraction, Classification, and Storage as separate granular commands.

## Key Components to Build
1. **Saga State**: Move \FileProcessingState.cs\ to track ID, FilePath, Status, and progress data.
2. **Events & Commands**: Formalize granular commands (e.g., \DetectFileTypeCommand\, \ClassifyDocumentCommand\) and output events (e.g., \FileTypeIdentifiedEvent\, \ExtractionCompletedEvent\).
3. **Granular Handlers**: Break down the single \FileProcessingPipeline\ handler into dedicated smaller CQRS handlers (one for Extraction, one for Classification, one for Metadata).
4. **Saga Class implementation**: Implement \Saga<FileProcessingState>\ to catch the \FileDetectedEvent\, emit the next command, and transition the processing status until completion or failure.
5. **Data Persistence**: Tie Wolverine's state persistence into the SQLite Database (using \Wolverine.EntityFrameworkCore\).
6. **Adapt the Tests**: Rearchitect \PipelineTests\, \ClassificationRegressionTests\, and \SkillTests\ to wait for saga completion (e.g., \ITrackedSession\) rather than awaiting a singular async pipeline step.