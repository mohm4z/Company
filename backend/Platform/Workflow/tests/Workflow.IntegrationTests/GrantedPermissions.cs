using Workflow.Application.Ports;

namespace Workflow.IntegrationTests;

/// <summary>The permissions of the caller in a test: no request carries them here, so the test says what they are.</summary>
internal sealed class GrantedPermissions(params string[] codes) : ICallerPermissions
{
    private HashSet<string> _codes = new(codes, StringComparer.Ordinal);

    public IReadOnlySet<string> Current => _codes;

    public void Set(params string[] granted) => _codes = new HashSet<string>(granted, StringComparer.Ordinal);
}
