using BB.Domain;
using Integration.Domain.Errors;

namespace Integration.Domain.Bindings;

/// <summary>Errors of capability bindings, built from the Integration catalog (<see cref="IntegrationErrorCodes"/>).</summary>
public static class BindingErrors
{
    public static readonly Error ConnectionRequired = IntegrationErrorCodes.Binding.Connection.Required.ToError();

    public static Error CapabilityUnknown(string capabilityId) => IntegrationErrorCodes.Binding.Capability.Unknown.ToError();

    public static Error ConnectionUnknown(string connectionId) => IntegrationErrorCodes.Binding.Connection.Unknown.ToError();

    public static Error ConnectorDoesNotServe(string connectionId, string capabilityId) =>
        IntegrationErrorCodes.Binding.Connection.WrongCapability.ToError();
}
