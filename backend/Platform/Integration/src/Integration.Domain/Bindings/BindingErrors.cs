using BB.Domain;

namespace Integration.Domain.Bindings;

public static class BindingErrors
{
    public static Error CapabilityUnknown(string capabilityId) =>
        Error.NotFound("Binding.Capability.Unknown", $"There is no capability '{capabilityId}'.");

    public static Error ConnectionUnknown(string connectionId) =>
        Error.Validation("Binding.Connection.Unknown", $"Connection '{connectionId}' was not found.", "connectionId");

    public static Error ConnectorDoesNotServe(string connectionId, string capabilityId) =>
        Error.Validation("Binding.Connection.WrongCapability", $"Connection '{connectionId}' does not implement '{capabilityId}'.", "connectionId");
}
