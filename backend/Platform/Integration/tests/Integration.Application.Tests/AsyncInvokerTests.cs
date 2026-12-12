using Google.Protobuf;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Invoke;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Infrastructure.Async;
using Integration.Infrastructure.Invocation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Integration.Application.Tests;

/// <summary>
/// One attempt of an async request (docs/plans/INTEGRATION-PLAN.md §8 step 2) against a scripted connector: what each vendor
/// answer becomes for the worker (succeeded, rejected, permanent, transient, paused), the request id as idempotency key,
/// the calls-log row per attempt, the timeout, and the per-pod circuit breaker. The state changes that follow are
/// <see cref="AsyncRequestTests"/>; the whole loop against Oracle and Kafka is the live test.
/// </summary>
public sealed class AsyncInvokerTests : IDisposable
{
    private const string Caller = "sales-api";
    private const string ConnectorId = "testpartner";
    private const string ConnectionId = "crm-1";

    private static readonly OperationInfo Upsert = IntegrationOperations.Get(IntegrationOperations.CrmUpsertCustomer);

    private readonly ScriptedCrm _crm = new();
    private readonly FakeConfig _config = new();
    private readonly FakeCallLog _calls = new();
    private readonly SyncResilience _resilience = new(TimeProvider.System);
    private readonly IntegrationMetrics _metrics;
    private readonly ServiceProvider _services;
    private readonly IntegrationCallerOptions _callers = new()
    {
        Callers = { [Caller] = new IntegrationCallerOptions.CallerEntry { Capabilities = [IntegrationCapabilities.Crm] } },
    };

    public AsyncInvokerTests()
    {
        _metrics = new IntegrationMetrics(_resilience);
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IAsyncHandler<UpsertCustomerRequest, UpsertCustomerResult>>(ConnectorServices.HandlerKey(ConnectorId, Upsert.Id), _crm);
        _services = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _metrics.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task Success_returns_the_result_as_protobuf_JSON_and_passes_the_request_id_as_idempotency_key()
    {
        var request = Request();

        var result = await Attempt(request);

        Assert.Equal(AsyncAttemptKind.Succeeded, result.Kind);
        Assert.Equal(CallOutcome.Success, result.Outcome);
        Assert.Equal("""{ "crmCustomerId": "CRM-1" }""", result.ResultJson);
        Assert.Null(result.ErrorId);
        Assert.Equal(request.Id.ToString(), Assert.Single(_crm.KeysSeen));
        var row = Assert.Single(_calls.Rows);
        Assert.Equal(CallDirection.AsyncAttempt, row.Direction);
        Assert.Equal(1, row.Attempt);
        Assert.Equal(request.Id.ToString(), row.RequestId);
        Assert.Equal("customer-7", row.CorrelationId);
        Assert.Equal(ConnectionId, row.ConnectionId);
        Assert.Equal(result.CallId, row.Id);
    }

    [Fact]
    public async Task The_attempt_number_of_the_row_follows_the_request()
    {
        var request = Request();
        request.RecordAttempt(ConnectionId, Guid.NewGuid(), "Unavailable", "E1", "503", DateTime.UtcNow);
        request.RecordAttempt(ConnectionId, Guid.NewGuid(), "Unavailable", "E2", "503", DateTime.UtcNow);

        await Attempt(request);

        Assert.Equal(3, Assert.Single(_calls.Rows).Attempt);
    }

    [Theory]
    [InlineData(ConnectorResultKind.TransientFailure, "Transient", CallOutcome.Unavailable)]
    [InlineData(ConnectorResultKind.PermanentFailure, "Permanent", CallOutcome.Unavailable)]
    [InlineData(ConnectorResultKind.Invalid, "Permanent", CallOutcome.Invalid)]
    public async Task A_vendor_failure_is_transient_or_permanent_with_an_error_id(ConnectorResultKind answer, string expected, CallOutcome outcome)
    {
        var kind = Enum.Parse<AsyncAttemptKind>(expected);
        _crm.Answer = (_, _) => Task.FromResult(answer switch
        {
            ConnectorResultKind.TransientFailure => ConnectorResult<UpsertCustomerResult>.TransientFailure("503"),
            ConnectorResultKind.PermanentFailure => ConnectorResult<UpsertCustomerResult>.PermanentFailure("401"),
            _ => ConnectorResult<UpsertCustomerResult>.Invalid("400"),
        });

        var result = await Attempt(Request());

        Assert.Equal(kind, result.Kind);
        Assert.Equal(outcome, result.Outcome);
        Assert.NotNull(result.ErrorId);
        Assert.Equal(result.ErrorId, Assert.Single(_calls.Rows).ErrorId);
    }

    [Fact]
    public async Task A_refusal_is_rejected_with_the_vendor_code()
    {
        _crm.Answer = (_, _) => Task.FromResult(ConnectorResult<UpsertCustomerResult>.Rejected("crm.refused", "no"));

        var result = await Attempt(Request());

        Assert.Equal(AsyncAttemptKind.Rejected, result.Kind);
        Assert.Equal("crm.refused", result.RejectionCode);
    }

    [Fact]
    public async Task A_vendor_that_cannot_be_reached_or_throws_is_transient()
    {
        _crm.Answer = (_, _) => throw new HttpRequestException(HttpRequestError.ConnectionError);
        Assert.Equal(AsyncAttemptKind.Transient, (await Attempt(Request())).Kind);

        _crm.Answer = (_, _) => throw new InvalidOperationException("bug");
        Assert.Equal(AsyncAttemptKind.Transient, (await Attempt(Request())).Kind);
    }

    [Fact]
    public async Task A_slow_vendor_is_cancelled_at_the_policy_timeout_and_is_transient()
    {
        _config.Policy = PolicyValues.Default with { TimeoutMs = 300 };
        _crm.Answer = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ConnectorResult<UpsertCustomerResult>.Success(new UpsertCustomerResult());
        };

        var started = DateTime.UtcNow;
        var result = await Attempt(Request());

        Assert.Equal(AsyncAttemptKind.Transient, result.Kind);
        Assert.Equal(CallOutcome.Timeout, result.Outcome);
        Assert.True(_crm.SawCancellation);
        Assert.InRange((DateTime.UtcNow - started).TotalMilliseconds, 250, 3_000);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_disabled_connection_or_binding_pauses_without_a_vendor_call_or_calls_log_row(bool connectionEnabled, bool bindingEnabled)
    {
        _config.ConnectionEnabled = connectionEnabled;
        _config.BindingEnabled = bindingEnabled;

        var result = await Attempt(Request());

        Assert.Equal(AsyncAttemptKind.Paused, result.Kind);
        Assert.Equal(0, _crm.Calls);
        Assert.Empty(_calls.Rows);
    }

    [Fact]
    public async Task A_caller_without_the_capability_or_an_unbound_capability_fails_permanently()
    {
        var forbidden = await Attempt(Request(caller: "inventory-api"));
        Assert.Equal((AsyncAttemptKind.Permanent, CallOutcome.Forbidden), (forbidden.Kind, forbidden.Outcome));

        _config.Bound = false;
        var unbound = await Attempt(Request());
        Assert.Equal((AsyncAttemptKind.Permanent, CallOutcome.NotConfigured), (unbound.Kind, unbound.Outcome));
        Assert.Equal(0, _crm.Calls);
        Assert.Equal(2, _calls.Rows.Count);
    }

    [Fact]
    public async Task A_payload_that_is_not_the_contract_message_fails_permanently()
    {
        var request = AsyncRequest.Receive(Guid.NewGuid(), Upsert.Id, Caller, """{"noSuchField": 1}""", null, null, true, null, DateTime.UtcNow);

        var result = await Attempt(request);

        Assert.Equal((AsyncAttemptKind.Permanent, CallOutcome.Invalid), (result.Kind, result.Outcome));
        Assert.Equal(0, _crm.Calls);
    }

    [Fact]
    public async Task The_circuit_opens_after_transient_failures_and_then_no_vendor_call_is_made()
    {
        _config.Policy = PolicyValues.Default with { BreakerMinimumThroughput = 3, BreakerFailureRatioPercent = 50, BreakerBreakSeconds = 60 };
        _crm.Answer = (_, _) => Task.FromResult(ConnectorResult<UpsertCustomerResult>.TransientFailure("503"));
        for (var i = 0; i < 3; i++)
        {
            await Attempt(Request());
        }

        var result = await Attempt(Request());

        Assert.Equal(AsyncAttemptKind.Transient, result.Kind);
        Assert.Contains("circuit", result.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, _crm.Calls);
    }

    [Fact]
    public async Task Masked_level_logs_the_bodies_with_the_tax_number_masked()
    {
        _config.LogLevel = CallLogLevel.Masked;

        await Attempt(Request());

        var row = Assert.Single(_calls.Rows);
        Assert.Contains("***********0003", row.RequestPayload, StringComparison.Ordinal);
        Assert.DoesNotContain("300123456700003", row.RequestPayload, StringComparison.Ordinal);
        Assert.Contains("CRM-1", row.ResponsePayload, StringComparison.Ordinal);
    }

    private static AsyncRequest Request(string caller = Caller)
    {
        var payload = JsonFormatter.Default.Format(new UpsertCustomerRequest
        {
            ExternalRef = "customer-7", Name = "Sara", Email = "sara@example.com", TaxNumber = "300123456700003",
        });
        return AsyncRequest.Receive(Guid.NewGuid(), Upsert.Id, caller, payload, "customer-7", "customer-7", true, null, DateTime.UtcNow);
    }

    private Task<AsyncAttemptResult> Attempt(AsyncRequest request) =>
        new AsyncInvoker(
                _services, _config, new NoSecrets(), new Catalog(), new PlainHttpClients(), new IntegrationApplicationOptions { EnforceAllowedHosts = false },
                new StaticOptions(_callers), _resilience, _metrics, _calls, TimeProvider.System, NullLogger<AsyncInvoker>.Instance)
            .AttemptAsync(request, CancellationToken.None);

    private sealed class ScriptedCrm : IAsyncHandler<UpsertCustomerRequest, UpsertCustomerResult>
    {
        private int _calls;

        public Func<UpsertCustomerRequest, CancellationToken, Task<ConnectorResult<UpsertCustomerResult>>> Answer { get; set; } =
            (_, _) => Task.FromResult(ConnectorResult<UpsertCustomerResult>.Success(new UpsertCustomerResult { CrmCustomerId = "CRM-1" }));

        public int Calls => _calls;

        public bool SawCancellation { get; private set; }

        public List<string?> KeysSeen { get; } = [];

        public async Task<ConnectorResult<UpsertCustomerResult>> HandleAsync(UpsertCustomerRequest request, ConnectorContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            KeysSeen.Add(context.IdempotencyKey);
            try
            {
                return await Answer(request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                SawCancellation = true;
                throw;
            }
        }
    }

    private sealed class FakeConfig : IConnectionConfigStore
    {
        public bool Bound { get; set; } = true;

        public bool BindingEnabled { get; set; } = true;

        public bool ConnectionEnabled { get; set; } = true;

        public CallLogLevel LogLevel { get; set; } = CallLogLevel.Metadata;

        public PolicyValues Policy { get; set; } = PolicyValues.Default with { TimeoutMs = 2_000 };

        public Task<ConnectionConfig?> GetConnectionAsync(string connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<ConnectionConfig?>(connectionId == ConnectionId
                ? new ConnectionConfig(ConnectionId, ConnectorId, ConnectionEnabled, """{"baseUrl":"http://localhost:5099"}""", LogLevel, 1,
                    new Dictionary<string, PolicyValues> { [Upsert.Id] = Policy })
                : null);

        public Task<BindingConfig?> GetBindingAsync(string capabilityId, CancellationToken cancellationToken) =>
            Task.FromResult(Bound && capabilityId == IntegrationCapabilities.Crm ? new BindingConfig(capabilityId, ConnectionId, BindingEnabled, 1) : null);
    }

    private sealed class Catalog : IConnectorCatalog
    {
        private static readonly ConnectorDescriptor Descriptor = new MockPartnerConnector().Descriptor with { Id = ConnectorId, Operations = [Upsert.Id] };

        public IReadOnlyList<ConnectorDescriptor> Connectors => [Descriptor];

        public ConnectorDescriptor? Find(string connectorId) => connectorId == ConnectorId ? Descriptor : null;
    }

    private sealed class FakeCallLog : ICallLog
    {
        public List<Call> Rows { get; } = [];

        public Task WriteAsync(Call call, CancellationToken cancellationToken)
        {
            lock (Rows)
            {
                Rows.Add(call);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class NoSecrets : ISecretStore
    {
        public ValueTask<string?> GetAsync(string connectionId, string name, CancellationToken cancellationToken) => ValueTask.FromResult<string?>("key");
    }

    private sealed class PlainHttpClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class StaticOptions(IntegrationCallerOptions value) : IOptionsMonitor<IntegrationCallerOptions>
    {
        public IntegrationCallerOptions CurrentValue => value;

        public IntegrationCallerOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<IntegrationCallerOptions, string?> listener) => null;
    }
}
