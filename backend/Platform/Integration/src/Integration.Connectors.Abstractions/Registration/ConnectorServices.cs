using Integration.Connectors.Abstractions.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Connectors.Abstractions.Registration;

/// <summary>
/// Where a connector registers its handlers (<see cref="IConnector.ConfigureServices"/>). Each registration is a keyed
/// scoped service (key: <see cref="HandlerKey"/>) and is recorded in <see cref="Registrations"/>, so the connector
/// registry can check at start that it belongs to an operation, event or query the descriptor declares.
/// </summary>
public sealed class ConnectorServices
{
    private readonly List<HandlerRegistration> _registrations;

    internal ConnectorServices(IServiceCollection services, string connectorId, List<HandlerRegistration> registrations)
    {
        Services = services;
        ConnectorId = connectorId;
        _registrations = registrations;
    }

    /// <summary>For the connector's own helpers (mappers, options). Not for handlers: use the methods below.</summary>
    public IServiceCollection Services { get; }

    public string ConnectorId { get; }

    public IReadOnlyList<HandlerRegistration> Registrations => _registrations;

    /// <summary>The DI key of a handler: <c>{connectorId}/{name}</c> (operation id, event type, query name or <c>test</c>).</summary>
    public static string HandlerKey(string connectorId, string name) => $"{connectorId}/{name}";

    public ConnectorServices AddConnectionTester<TTester>()
        where TTester : class, IConnectionTester =>
        Add<IConnectionTester, TTester>(HandlerKind.ConnectionTester, HandlerRegistration.TestName);

    public ConnectorServices AddSyncHandler<TRequest, TResponse, THandler>(string operationId)
        where THandler : class, ISyncHandler<TRequest, TResponse> =>
        Add<ISyncHandler<TRequest, TResponse>, THandler>(HandlerKind.Sync, operationId);

    public ConnectorServices AddAsyncHandler<TRequest, TResult, THandler>(string operationId)
        where THandler : class, IAsyncHandler<TRequest, TResult> =>
        Add<IAsyncHandler<TRequest, TResult>, THandler>(HandlerKind.Async, operationId);

    public ConnectorServices AddInboundEventHandler<THandler>(string eventType)
        where THandler : class, IInboundEventHandler =>
        Add<IInboundEventHandler, THandler>(HandlerKind.InboundEvent, eventType);

    public ConnectorServices AddInboundQueryHandler<THandler>(string queryName)
        where THandler : class, IInboundQueryHandler =>
        Add<IInboundQueryHandler, THandler>(HandlerKind.InboundQuery, queryName);

    private ConnectorServices Add<TService, TImplementation>(HandlerKind kind, string name)
        where TService : class
        where TImplementation : class, TService
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Services.AddKeyedScoped<TService, TImplementation>(HandlerKey(ConnectorId, name));
        _registrations.Add(new HandlerRegistration(ConnectorId, kind, name, typeof(TService)));
        return this;
    }
}

public enum HandlerKind
{
    ConnectionTester = 1,
    Sync = 2,
    Async = 3,
    InboundEvent = 4,
    InboundQuery = 5,
}

/// <summary>One handler a connector registered.</summary>
public sealed record HandlerRegistration(string ConnectorId, HandlerKind Kind, string Name, Type ServiceType)
{
    public const string TestName = "test";
}
