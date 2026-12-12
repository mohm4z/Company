using BB.Security.ServiceTokens;
using Integration.Application.Abstractions;
using Integration.Application.Features.Access;
using Integration.Application.Features.AsyncRequests;
using Integration.Application.Features.Bindings;
using Integration.Application.Features.Callers;
using Integration.Application.Features.Connections.Queries;
using Integration.Application.Features.Inbound;
using Integration.Application.Features.Invoke;
using Integration.Application.Features.Overview;
using Integration.Application.Features.Partners;
using Integration.Connectors.Abstractions;
using Integration.Connectors.MockPartner;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Domain.InboundMessages.Enums;
using Integration.Infrastructure.Inbound.Queries;
using Microsoft.Extensions.Logging.Abstractions;

namespace Integration.Application.Tests;

/// <summary>
/// Phase I7 (docs/plans/INTEGRATION-PLAN.md §11, §13, §14): the DTOs' <c>actions</c> follow the caller's permissions and the
/// row's state; the overview's health, badges and actions; the callers list; the Gateway's service-token warm-up.
/// </summary>
public sealed class ManagementActionsTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
    private static readonly IntegrationAccess Admin = new(CanManage: true, CanManageSecrets: true, CanReplay: true, CanViewPayloads: true);

    [Theory]
    [InlineData(AsyncRequestState.Failed, "replay,viewPayloads")]
    [InlineData(AsyncRequestState.Pending, "cancel,viewPayloads")]
    [InlineData(AsyncRequestState.WaitingRetry, "cancel,viewPayloads")]
    [InlineData(AsyncRequestState.Paused, "cancel,viewPayloads")]
    [InlineData(AsyncRequestState.Succeeded, "viewPayloads")]
    [InlineData(AsyncRequestState.Cancelled, "viewPayloads")]
    public void An_async_request_offers_replay_or_cancel_by_state(AsyncRequestState state, string expected)
    {
        Assert.Equal(expected, string.Join(',', IntegrationActions.For(Request(state), Admin).Actions));
    }

    [Fact]
    public void A_View_only_user_gets_no_action_anywhere()
    {
        var viewer = IntegrationAccess.ReadOnly;

        Assert.Empty(IntegrationActions.For(Request(AsyncRequestState.Failed), viewer).Actions);
        Assert.Empty(IntegrationActions.For(Message(InboundMessageState.Failed), viewer).Actions);
        var partner = IntegrationActions.For(Partner(enabled: true, activeKeys: 1), viewer);
        Assert.Empty(partner.Actions);
        Assert.All(partner.Keys, k => Assert.Empty(k.Actions));
        Assert.Empty(IntegrationActions.For(Binding(), viewer).Actions);
    }

    [Fact]
    public void Replay_needs_the_Replay_permission_and_bodies_need_ViewPayloads()
    {
        var operatorOnly = IntegrationAccess.ReadOnly with { CanReplay = true };
        var readerOfBodies = IntegrationAccess.ReadOnly with { CanViewPayloads = true };

        Assert.Equal(["replay"], IntegrationActions.For(Message(InboundMessageState.Failed), operatorOnly).Actions);
        Assert.Empty(IntegrationActions.For(Message(InboundMessageState.Processed), operatorOnly).Actions);
        Assert.Equal(["viewPayloads"], IntegrationActions.For(Message(InboundMessageState.Failed), readerOfBodies).Actions);
    }

    [Fact]
    public void A_partner_offers_disable_or_enable_and_edit_with_Manage_and_keys_with_ManageSecrets()
    {
        var manager = IntegrationAccess.ReadOnly with { CanManage = true };
        var keeper = IntegrationAccess.ReadOnly with { CanManageSecrets = true };

        Assert.Equal(["disable", "edit"], IntegrationActions.For(Partner(enabled: true, activeKeys: 1), manager).Actions);
        Assert.Equal(["enable", "edit"], IntegrationActions.For(Partner(enabled: false, activeKeys: 1), manager).Actions);
        var withOneKey = IntegrationActions.For(Partner(enabled: true, activeKeys: 1), keeper);
        Assert.Equal(["createKey"], withOneKey.Actions);
        // The revoked key offers nothing; the active one can be revoked.
        Assert.Equal(["revoke"], withOneKey.Keys.Single(k => k.RevokedAtUtc is null).Actions);
        Assert.Empty(withOneKey.Keys.Single(k => k.RevokedAtUtc is not null).Actions);
        // Two active keys (a rotation): no third one until one is revoked.
        Assert.Empty(IntegrationActions.For(Partner(enabled: true, activeKeys: 2), keeper).Actions);
    }

    [Fact]
    public void A_binding_offers_edit_with_Manage()
    {
        Assert.Equal(["edit"], IntegrationActions.For(Binding(), IntegrationAccess.ReadOnly with { CanManage = true }).Actions);
    }

    [Fact]
    public async Task A_success_after_the_circuit_opened_closes_the_badge()
    {
        var store = new FakeOverviewStore
        {
            Activity = { ["crm"] = ConnectionActivity.None with { LastCircuitOpenAtUtc = Now.AddSeconds(-3), LastSuccessAtUtc = Now.AddSeconds(-1) } },
        };
        var handler = new GetOverviewQueryHandler(new FakeConnections(Row("crm", enabled: true, ["crm"])), store, new Catalog(), new FixedClock());

        Assert.False((await handler.Handle(IntegrationAccess.ReadOnly, CancellationToken.None)).Connections.Single().CircuitOpen);
    }

    [Fact]
    public async Task The_overview_shows_health_badges_queues_and_actions_per_connection()
    {
        var store = new FakeOverviewStore
        {
            Activity =
            {
                // Calls and a failure in 24 h, but the last call worked: degraded.
                ["crm"] = new ConnectionActivity(10, 2, Now.AddMinutes(-1), CallOutcome.Success, null, Now.AddMinutes(-1), null, 1, 0, 3),
                // Refused by an open circuit 5 s ago, after its last success: failing, badge circuitOpen.
                ["verify"] = new ConnectionActivity(4, 4, Now.AddSeconds(-5), CallOutcome.Unavailable, null, Now.AddMinutes(-10), Now.AddSeconds(-5), 0, 2, 0),
            },
            InboundFailed = { ["mockpartner"] = 7 },
        };
        var handler = new GetOverviewQueryHandler(
            new FakeConnections(Row("crm", enabled: true, ["crm"]), Row("verify", enabled: true, ["party-verification"]), Row("spare", enabled: false, [])),
            store, new Catalog(), new FixedClock());

        var overview = await handler.Handle(Admin with { CanManage = true }, CancellationToken.None);

        var crm = overview.Connections.Single(c => c.Id == "crm");
        Assert.Equal(ConnectionHealth.Degraded, crm.Health);
        Assert.Equal((10, 2, 1, 3, 7), (crm.Calls24h, crm.Failures24h, crm.AsyncWaitingRetry, crm.AsyncFailed, crm.InboundFailed));
        Assert.Empty(crm.Badges);
        Assert.Equal(["disable", "test"], crm.Actions);
        Assert.Equal("Mock partner", crm.ConnectorName);

        var verify = overview.Connections.Single(c => c.Id == "verify");
        Assert.True(verify.CircuitOpen);
        Assert.Equal(ConnectionHealth.Failing, verify.Health);
        Assert.Equal(["circuitOpen"], verify.Badges);
        Assert.Equal(2, verify.AsyncPaused);

        var spare = overview.Connections.Single(c => c.Id == "spare");
        Assert.Equal(ConnectionHealth.Disabled, spare.Health);
        Assert.Equal(["disabled", "notBound"], spare.Badges);
        Assert.Equal(["enable", "test"], spare.Actions);
        Assert.Same(store.Totals, overview.Totals);
        Assert.Equal(Now, overview.GeneratedAtUtc);

        var asViewer = await handler.Handle(IntegrationAccess.ReadOnly, CancellationToken.None);
        Assert.All(asViewer.Connections, c => Assert.Empty(c.Actions));
    }

    [Fact]
    public void Health_comes_from_the_newest_of_the_last_call_and_the_last_test()
    {
        var test = new LastTestDto(CallOutcome.Success, Now, Guid.NewGuid(), null);
        Assert.Equal(ConnectionHealth.Healthy, GetOverviewQueryHandler.Health(true, false, ConnectionActivity.None with { LastTest = test, LastCallAtUtc = Now.AddMinutes(-5), LastCallOutcome = CallOutcome.Timeout }));
        Assert.Equal(ConnectionHealth.Failing, GetOverviewQueryHandler.Health(true, false, ConnectionActivity.None with { LastTest = test with { Outcome = CallOutcome.Unavailable } }));
        Assert.Equal(ConnectionHealth.Unknown, GetOverviewQueryHandler.Health(true, false, ConnectionActivity.None));
        // A business answer (Rejected) is not a failure.
        Assert.Equal(ConnectionHealth.Healthy, GetOverviewQueryHandler.Health(true, false, ConnectionActivity.None with { LastCallAtUtc = Now, LastCallOutcome = CallOutcome.Rejected }));
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(5, true)]
    public async Task The_circuit_badge_lasts_the_longest_break_time_of_the_connection(int secondsAgo, bool open)
    {
        var row = Row("crm", enabled: true, ["crm"]) with
        {
            Policies = [new PolicyRow("crm.upsert-customer", PolicyValues.Default with { BreakerBreakSeconds = 10 })],
        };
        var store = new FakeOverviewStore
        {
            Activity = { ["crm"] = ConnectionActivity.None with { LastCircuitOpenAtUtc = Now.AddSeconds(-secondsAgo), LastSuccessAtUtc = Now.AddHours(-1) } },
        };
        var handler = new GetOverviewQueryHandler(new FakeConnections(row), store, new Catalog(), new FixedClock());

        var card = (await handler.Handle(IntegrationAccess.ReadOnly, CancellationToken.None)).Connections.Single();

        // Default break is 15 s; the connection's longest is max(15, 10) = 15.
        Assert.Equal(open, card.CircuitOpen);
    }

    [Fact]
    public void Callers_list_their_known_and_unknown_capabilities_and_their_results_topic()
    {
        var options = new IntegrationCallerOptions
        {
            Callers =
            {
                ["sales-api"] = new() { Capabilities = ["party-verification", "crm", "crm"] },
                ["inventory-api"] = new() { Capabilities = ["party-verfication"] },
            },
        };

        var callers = new ListCallersQueryHandler(new IntegrationAsyncOptions()).Handle(options);

        Assert.Equal(["inventory-api", "sales-api"], callers.Select(c => c.ClientId));
        var sales = callers.Single(c => c.ClientId == "sales-api");
        Assert.Equal(["crm", "party-verification"], sales.Capabilities);
        Assert.Empty(sales.UnknownCapabilities);
        Assert.Equal("integration.results.sales.v1", sales.ResultsTopic);
        Assert.Equal(["party-verfication"], callers.Single(c => c.ClientId == "inventory-api").UnknownCapabilities);
        Assert.All(callers, c => Assert.Empty(c.Actions));
    }

    [Fact]
    public async Task The_Gateway_gets_its_Sales_token_at_start_and_tries_again_when_Identity_is_not_ready()
    {
        var tokens = new FlakyTokens(failures: 2);
        using var warmUp = new ServiceTokenWarmUp(tokens, NullLogger<ServiceTokenWarmUp>.Instance) { Delays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero] };

        await warmUp.StartAsync(CancellationToken.None);
        await (warmUp.ExecuteTask ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, tokens.Calls);
        Assert.Equal(("sales", "sales.internal"), tokens.Last);
    }

    [Fact]
    public async Task The_warm_up_gives_up_quietly_and_never_fails_the_start()
    {
        var tokens = new FlakyTokens(failures: 100);
        using var warmUp = new ServiceTokenWarmUp(tokens, NullLogger<ServiceTokenWarmUp>.Instance) { Delays = [TimeSpan.Zero] };

        await warmUp.StartAsync(CancellationToken.None);
        await (warmUp.ExecuteTask ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, tokens.Calls);
        Assert.True(warmUp.ExecuteTask!.IsCompletedSuccessfully);
    }

    private static AsyncRequestDto Request(AsyncRequestState state) => new(
        Guid.NewGuid(), "crm.upsert-customer", "sales-api", "c-1", "c-1", state, 1, null, "crm", null, null, null, null, Now, Now, null);

    private static InboundMessageDto Message(InboundMessageState state) => new(
        Guid.NewGuid(), "acme", "party-verification.revoked", "e-1", state, 1, "party-verification", null, null, null, Now, Now, null);

    private static PartnerDto Partner(bool enabled, int activeKeys)
    {
        var keys = Enumerable.Range(0, activeKeys).Select(i => new PartnerKeyDto($"k{i}", Now, null, null, Active: true))
            .Append(new PartnerKeyDto("old", Now.AddDays(-30), null, Now.AddDays(-1), Active: false))
            .ToList();
        return new PartnerDto("acme", "Acme", "mockpartner", enabled, [], [], [], 60, 1, Now, Now, "admin", keys);
    }

    private static BindingDto Binding() => new("crm", [], "crm", true, 1, Now, "admin");

    private static ConnectionRow Row(string id, bool enabled, IReadOnlyList<string> bound) =>
        new(id, "mockpartner", id, enabled, "{}", CallLogLevel.Metadata, 1, Now, "admin", [], [], bound);

    private sealed class FakeConnections(params ConnectionRow[] rows) : IConnectionReadStore
    {
        public Task<IReadOnlyList<ConnectionRow>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ConnectionRow>>(rows);

        public Task<ConnectionRow?> GetAsync(string id, CancellationToken cancellationToken) => Task.FromResult(rows.FirstOrDefault(r => r.Id == id));
    }

    private sealed class FakeOverviewStore : IOverviewReadStore
    {
        public Dictionary<string, ConnectionActivity> Activity { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> InboundFailed { get; } = new(StringComparer.Ordinal);

        public OverviewTotalsDto Totals { get; } = new(1, 2, 3, 4, 5, 6);

        public Task<IReadOnlyDictionary<string, ConnectionActivity>> ConnectionActivityAsync(
            IReadOnlyCollection<string> connectionIds, DateTime sinceUtc, CancellationToken cancellationToken)
        {
            Assert.Equal(Now.AddHours(-24), sinceUtc);
            return Task.FromResult<IReadOnlyDictionary<string, ConnectionActivity>>(Activity);
        }

        public Task<IReadOnlyDictionary<string, int>> InboundFailedByConnectorAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, int>>(InboundFailed);

        public Task<OverviewTotalsDto> TotalsAsync(CancellationToken cancellationToken) => Task.FromResult(Totals);
    }

    private sealed class Catalog : IConnectorCatalog
    {
        private static readonly ConnectorDescriptor Descriptor = new MockPartnerConnector().Descriptor;

        public IReadOnlyList<ConnectorDescriptor> Connectors => [Descriptor];

        public ConnectorDescriptor? Find(string connectorId) => connectorId == Descriptor.Id ? Descriptor : null;
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }

    private sealed class FlakyTokens(int failures) : IServiceTokenProvider
    {
        public int Calls { get; private set; }

        public (string Audience, string Scope) Last { get; private set; }

        public ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = (audience, scope);
            return Calls <= failures ? throw new ServiceTokenException("Identity is not ready.") : ValueTask.FromResult("token");
        }
    }
}
