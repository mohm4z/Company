namespace Workflow.Conformance;

/// <summary>
/// A test of the kit that calls a running service. Skipped when <see cref="ConformanceTarget.UrlVariable"/> is not set,
/// so a plain <c>dotnet test</c> of the solution needs no deployment.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConformanceFactAttribute : FactAttribute
{
    public ConformanceFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConformanceTarget.UrlVariable)))
        {
            Skip = $"Set {ConformanceTarget.UrlVariable} to the address of a running Workflow service to run the conformance kit.";
        }
    }
}
