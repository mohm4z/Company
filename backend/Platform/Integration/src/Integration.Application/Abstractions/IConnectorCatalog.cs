using Integration.Connectors.Abstractions;

namespace Integration.Application.Abstractions;

/// <summary>The connectors compiled into this host (the connector registry, validated at start).</summary>
public interface IConnectorCatalog
{
    IReadOnlyList<ConnectorDescriptor> Connectors { get; }

    ConnectorDescriptor? Find(string connectorId);
}
