using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Contracts.Operations;
using Integration.Infrastructure.Connectors;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Application.Tests;

/// <summary>docs/plans/INTEGRATION-PLAN.md §6: the registry lists every problem of the compiled-in connectors at start.</summary>
public sealed class ConnectorRegistryTests
{
    private static (ConnectorRegistry Registry, ServiceProvider Services) Build(Action<IServiceCollection> add)
    {
        var services = new ServiceCollection();
        add(services);
        var provider = services.BuildServiceProvider();
        return (new ConnectorRegistry(provider.GetServices<RegisteredConnector>()), provider);
    }

    [Fact]
    public void The_mock_partner_connector_is_valid_and_its_tester_is_keyed()
    {
        var (registry, provider) = Build(s => s.AddConnector<MockPartnerConnector>());

        Assert.Empty(registry.Validate());
        Assert.Equal(MockPartnerConnector.Id, Assert.Single(registry.Connectors).Id);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetKeyedService<IConnectionTester>(ConnectorServices.HandlerKey("mockpartner", HandlerRegistration.TestName)));
        Assert.Equal(["crm", "party-verification"], registry.Find("mockpartner")!.Capabilities().Order());
    }

    [Fact]
    public void No_connector_is_a_problem() =>
        Assert.Contains(Build(_ => { }).Registry.Validate(), p => p.Contains("No connector", StringComparison.Ordinal));

    [Fact]
    public void A_duplicate_id_is_a_problem() =>
        Assert.Contains(Build(s => s.AddConnector<MockPartnerConnector>().AddConnector<MockPartnerConnector>()).Registry.Validate(),
            p => p.Contains("registered 2 times", StringComparison.Ordinal));

    [Fact]
    public void Every_problem_of_a_bad_connector_is_listed()
    {
        var problems = Build(s => s.AddConnector<BadConnector>()).Registry.Validate();

        Assert.Contains(problems, p => p.Contains("the id must be", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("names (en, ar)", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'no.such-op' is not in the contract", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("listed 2 times", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("secret", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("no usable JSON Schema", StringComparison.Ordinal));
        // A sync handler for an async operation, and one for an operation not declared.
        Assert.Contains(problems, p => p.Contains("Sync handler is registered for 'crm.upsert-customer'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("InboundEvent handler is registered for 'undeclared'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sync_operation_without_its_handler_or_with_the_wrong_messages_is_a_problem()
    {
        var missing = Build(s => s.AddConnector<VerifyConnector>()).Registry.Validate();
        Assert.Contains(missing, p => p.Contains("declares the sync operation 'party-verification.verify' but registers no sync handler", StringComparison.Ordinal));

        var wrong = Build(s => s.AddConnector<WrongVerifyConnector>()).Registry.Validate();
        Assert.Contains(wrong, p => p.Contains("must be an ISyncHandler<VerifyRequest, VerifyPartyResult>", StringComparison.Ordinal));
    }

    [Fact]
    public void An_async_operation_without_its_async_handler_is_a_problem_from_phase_I4()
    {
        var missing = Build(s => s.AddConnector<CrmConnector>()).Registry.Validate();

        Assert.Contains(missing, p => p.Contains("declares the async operation 'crm.upsert-customer' but registers no async handler", StringComparison.Ordinal));
    }

    [Fact]
    public void An_inbound_event_without_its_handler_is_a_problem_from_phase_I5()
    {
        var missing = Build(s => s.AddConnector<CrmConnector>()).Registry.Validate();

        Assert.Contains(missing, p => p.Contains(
            "declares the inbound event 'party-verification.revoked' but registers no inbound event handler", StringComparison.Ordinal));
    }

    [Fact]
    public void An_inbound_query_without_its_handler_is_a_problem_from_phase_I6()
    {
        var missing = Build(s => s.AddConnector<CrmConnector>()).Registry.Validate();

        Assert.Contains(missing, p => p.Contains(
            "declares the inbound query 'customer-status' but registers no inbound query handler", StringComparison.Ordinal));
    }

    /// <summary>Declares crm.upsert-customer (and mockpartner's inbound event and query) and registers nothing for them.</summary>
    private sealed class CrmConnector : IConnector
    {
        public ConnectorDescriptor Descriptor { get; } = new MockPartnerConnector().Descriptor with
        {
            Id = "crm-only",
            Operations = [IntegrationOperations.CrmUpsertCustomer],
        };

        public void ConfigureServices(ConnectorServices services)
        {
        }
    }

    /// <summary>Declares party-verification.verify and registers nothing for it.</summary>
    private class VerifyConnector : IConnector
    {
        public ConnectorDescriptor Descriptor { get; } = new MockPartnerConnector().Descriptor with
        {
            Id = "verifier",
            Operations = [IntegrationOperations.PartyVerificationVerify],
        };

        public virtual void ConfigureServices(ConnectorServices services)
        {
        }
    }

    /// <summary>Registers a handler for party-verification.verify over the wrong message types.</summary>
    private sealed class WrongVerifyConnector : VerifyConnector
    {
        public override void ConfigureServices(ConnectorServices services) =>
            services.AddSyncHandler<string, string, Handler>(IntegrationOperations.PartyVerificationVerify);
    }

    private sealed class BadConnector : IConnector
    {
        public ConnectorDescriptor Descriptor { get; } = new()
        {
            Id = "Bad_Id",
            NameEn = "Bad",
            NameAr = "",
            Vendor = "Test",
            Version = "1",
            Operations = ["no.such-op", IntegrationOperations.CrmUpsertCustomer, IntegrationOperations.CrmUpsertCustomer],
            SettingsType = typeof(string),
            SecretNames = ["Key", "Key"],
        };

        public void ConfigureServices(ConnectorServices services)
        {
            services.AddSyncHandler<string, string, Handler>(IntegrationOperations.CrmUpsertCustomer);
            services.AddInboundEventHandler<EventHandler>("undeclared");
        }
    }

    private sealed class Handler : ISyncHandler<string, string>
    {
        public Task<ConnectorResult<string>> HandleAsync(string request, ConnectorContext context, CancellationToken cancellationToken) =>
            Task.FromResult(ConnectorResult<string>.Success(request));
    }

    private sealed class EventHandler : IInboundEventHandler
    {
        public Task<InboundMapResult> MapAsync(string eventType, ReadOnlyMemory<byte> body, ConnectorContext context, CancellationToken cancellationToken) =>
            Task.FromResult(InboundMapResult.Failure("not used"));
    }
}
