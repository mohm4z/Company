namespace Integration.Application.Features.Connections.Commands.SetConnectionSecret;

/// <summary>Sets or replaces one secret. The value is never stored in clear, logged or returned.</summary>
public sealed record SetConnectionSecretCommand(string Id, string Name, string? Value, long? Version)
{
    /// <summary>Never prints the value (records print every member by default).</summary>
    public override string ToString() => $"SetConnectionSecretCommand {{ Id = {Id}, Name = {Name}, Version = {Version} }}";
}
