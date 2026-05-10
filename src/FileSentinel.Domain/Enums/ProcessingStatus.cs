namespace FileSentinel.Domain;

public enum ProcessingStatus
{
    Detected,
    Detecting,
    TypeIdentified,
    Extracting,
    ContentExtracted,
    Classifying,
    Classified,
    ExtractingStructured,
    StructuredExtracted,
    Storing,
    Completed,
    Failed,
    CompensationFailed
}
