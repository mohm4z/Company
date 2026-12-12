using Integration.Connectors.Abstractions.Registration;

namespace Integration.Connectors.Abstractions;

/// <summary>
/// One third-party vendor (docs/plans/INTEGRATION-PLAN.md D5, §6). Compiled into the Integration hosts and registered with
/// <c>services.AddConnector&lt;TConnector&gt;()</c>. A connector translates (protocol, auth, mapping, vendor error codes);
/// it makes no business decision (D6), keeps no static state and has no database.
/// </summary>
public interface IConnector
{
    ConnectorDescriptor Descriptor { get; }

    /// <summary>Registers the connector's handlers and tester (<see cref="ConnectorServices"/>).</summary>
    void ConfigureServices(ConnectorServices services);
}
