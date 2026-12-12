namespace Workflow.Application.Ports;

/// <summary>A competing transaction allocated this definition version or published another version into its live slot.</summary>
public sealed class DefinitionConflictException(Exception innerException)
    : Exception("The definition changed concurrently.", innerException);
