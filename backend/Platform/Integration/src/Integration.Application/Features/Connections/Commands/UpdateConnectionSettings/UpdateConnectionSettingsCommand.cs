using System.Text.Json;
using Integration.Domain.Connections.Enums;

namespace Integration.Application.Features.Connections.Commands.UpdateConnectionSettings;

/// <summary>Replaces a connection's settings (and optionally its name and log level). <paramref name="Version"/>: from <c>If-Match</c>.</summary>
public sealed record UpdateConnectionSettingsCommand(string Id, JsonElement Settings, string? Name, CallLogLevel? LogLevel, long? Version);
