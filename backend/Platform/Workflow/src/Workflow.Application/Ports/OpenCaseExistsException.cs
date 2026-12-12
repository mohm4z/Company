namespace Workflow.Application.Ports;

/// <summary>A concurrent start committed a case for the same definition, scope and business key.</summary>
public sealed class OpenCaseExistsException(Exception innerException)
    : Exception("The business key already has an open case.", innerException);
