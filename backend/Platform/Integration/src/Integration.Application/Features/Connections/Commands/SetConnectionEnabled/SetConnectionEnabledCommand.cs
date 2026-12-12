namespace Integration.Application.Features.Connections.Commands.SetConnectionEnabled;

public sealed record SetConnectionEnabledCommand(string Id, bool Enabled, long? Version);
