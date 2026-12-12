namespace Workflow.Application.Ports;

/// <summary>A competing transaction committed the final available place in a person's queue.</summary>
public sealed class QueueCapacityException(Exception innerException)
    : Exception("The queue reached its capacity before the assignment committed.", innerException);
