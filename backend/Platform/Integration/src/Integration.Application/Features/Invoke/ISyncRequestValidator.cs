namespace Integration.Application.Features.Invoke;

/// <summary>
/// The capability contract's own checks of a request (step 3 of the pipeline). A failure is the outcome
/// <c>Invalid</c>: a bug in the caller, never sent to the vendor. Register one per request type.
/// </summary>
public interface ISyncRequestValidator<in TRequest>
{
    /// <summary>The problems, as "field: message"; empty when the request is valid.</summary>
    IEnumerable<string> Validate(TRequest request);
}
