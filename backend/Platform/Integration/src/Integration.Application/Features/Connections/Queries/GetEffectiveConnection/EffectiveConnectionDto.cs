namespace Integration.Application.Features.Connections.Queries.GetEffectiveConnection;

/// <summary>
/// The connection as this pod's runtime sees it right now, through the config cache (not the database): what a call or
/// test on this pod would use. Two pods answering with different versions shows a change still on its way.
/// </summary>
public sealed record EffectiveConnectionDto(string Id, string ConnectorId, bool Enabled, long Version, string Pod, DateTime ReadAtUtc);
