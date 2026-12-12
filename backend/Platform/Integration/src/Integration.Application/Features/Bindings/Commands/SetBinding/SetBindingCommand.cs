namespace Integration.Application.Features.Bindings.Commands.SetBinding;

/// <summary>
/// Binds a capability to a connection (or changes or disables the binding). <paramref name="Version"/> from
/// <c>If-Match</c>: required when the binding exists, absent when it is created.
/// </summary>
public sealed record SetBindingCommand(string CapabilityId, string? ConnectionId, bool Enabled, long? Version);
