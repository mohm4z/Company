using System.Diagnostics;
using BB.Application.Idempotency;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Application.Features.Invoke;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Connectors.Abstractions.Registration;
using Integration.Connectors.MockPartner;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Infrastructure.Invocation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Integration.Application.Tests;

/// <summary>
/// The shared sync pipeline (docs/plans/INTEGRATION-PLAN.md §7 "Inside Integration") against a scripted connector: every
/// outcome of the §7 table, the budget and cancellation of the vendor call, the per-pod circuit breaker and limits, the
/// one retry of an idempotent operation, the kept reply of a non-idempotent one, and the calls-log row with masking.
/// </summary>
public sealed class SyncInvokerTests : IDisposable
{
    private const string Caller = "sales-api";
    private const string ConnectorId = "testpartner";
    private const string ConnectionId = "registry-1";

    private static readonly OperationInfo Verify = IntegrationOperations.Get(IntegrationOperations.PartyVerificationVerify);

    /// <summary>A made-up non-idempotent sync operation on the same capability, to exercise the idempotency keys.</summary>
    private static readonly OperationInfo Write = new("party-verification.test-write", IntegrationCapabilities.PartyVerification, OperationMode.Sync, Idempotent: false)
    {
        RequestType = typeof(VerifyRequest),
        ResultType = typeof(VerifyPartyResult),
    };

    private static readonly PolicyValues FastPolicy = PolicyValues.Default with { TimeoutMs = 2_000 };

    private readonly ScriptedHandler _handler = new();
    private readonly FakeConfig _config = new();
    private readonly FakeCallLog _calls = new();
    private readonly InMemoryIdempotency _idempotency = new();
    private readonly SyncResilience _resilience = new(TimeProvider.System);
    private readonly IntegrationMetrics _metrics;
    private readonly ServiceProvider _services;
    private readonly IntegrationCallerOptions _callers = new()
    {
        Callers = { [Caller] = new IntegrationCallerOptions.CallerEntry { Capabilities = [IntegrationCapabilities.PartyVerification] } },
    };

    public SyncInvokerTests()
    {
        _metrics = new IntegrationMetrics(_resilience);
        var services = new ServiceCollection();
        services.AddKeyedSingleton<ISyncHandler<VerifyRequest, VerifyPartyResult>>(ConnectorServices.HandlerKey(ConnectorId, Verify.Id), _handler);
        services.AddKeyedSingleton<ISyncHandler<VerifyRequest, VerifyPartyResult>>(ConnectorServices.HandlerKey(ConnectorId, Write.Id), _handler);
        services.AddSingleton<ISyncRequestValidator<VerifyRequest>, VerifyRequestValidator>();
        _services = services.BuildServiceProvider();
        _config.Policy = FastPolicy;
    }

    public void Dispose()
    {
        _metrics.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task A_valid_number_is_a_success_with_the_vendor_answer_and_no_error_id()
    {
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true, LegalName = "Acme" }));

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.Success, result.Outcome);
        Assert.True(result.Value!.IsValid);
        Assert.Equal("Acme", result.Value.LegalName);
        Assert.Null(result.ErrorId);
        var row = Assert.Single(_calls.Rows);
        Assert.Equal((result.CallId, CallOutcome.Success, ConnectionId, Caller, 1), (row.Id, row.Outcome, row.ConnectionId, row.Caller, row.Attempt));
    }

    [Fact]
    public async Task An_invalid_number_is_still_a_success_the_answer_says_not_valid()
    {
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = false }));

        var result = await Invoke(Verify, "300123456789000");

        Assert.Equal(CallOutcome.Success, result.Outcome);
        Assert.False(result.Value!.IsValid);
    }

    [Fact]
    public async Task A_vendor_refusal_is_rejected_with_its_code_and_an_error_id()
    {
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Rejected("REG-404", "Unknown number"));

        var result = await Invoke(Verify, "300123456789000");

        Assert.Equal(CallOutcome.Rejected, result.Outcome);
        Assert.Equal(("REG-404", "Unknown number"), (result.RejectionCode, result.RejectionMessage));
        Assert.NotNull(result.ErrorId);
        Assert.Equal("REG-404: Unknown number", Assert.Single(_calls.Rows).Detail);
    }

    [Fact]
    public async Task A_vendor_503_is_retried_once_then_unavailable()
    {
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.TransientFailure("HTTP 503"));

        var result = await Invoke(Verify, "300123456700503");

        Assert.Equal(CallOutcome.Unavailable, result.Outcome);
        Assert.Equal(2, _handler.Calls);
        Assert.NotNull(result.ErrorId);
        var row = Assert.Single(_calls.Rows);
        Assert.Equal((2, result.ErrorId), (row.Attempt, row.ErrorId));
    }

    [Fact]
    public async Task A_503_then_an_answer_succeeds_on_the_retry()
    {
        _handler.Answer = (_, _, n) => Task.FromResult(n == 1
            ? ConnectorResult<VerifyPartyResult>.TransientFailure("HTTP 503")
            : ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true }));

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.Success, result.Outcome);
        Assert.Equal(2, Assert.Single(_calls.Rows).Attempt);
    }

    [Fact]
    public async Task A_slow_vendor_times_out_at_the_connection_timeout_and_its_call_is_cancelled()
    {
        _config.Policy = FastPolicy with { TimeoutMs = 300 };
        _handler.Answer = Hang;

        var watch = Stopwatch.StartNew();
        var result = await Invoke(Verify, "300123456700999");

        Assert.Equal(CallOutcome.Timeout, result.Outcome);
        Assert.False(result.OutcomeUnknown); // idempotent: nothing to be unsure about
        Assert.True(_handler.SawCancellation);
        Assert.InRange(watch.ElapsedMilliseconds, 250, 1_500);
        Assert.Equal(1, _handler.Calls); // a timeout is not retried: the budget is spent
    }

    [Fact]
    public async Task The_caller_deadline_minus_the_reserve_caps_the_budget()
    {
        _config.Policy = FastPolicy with { TimeoutMs = 10_000 };
        _handler.Answer = Hang;

        var watch = Stopwatch.StartNew();
        var result = await Invoke(Verify, "300123456700999", deadline: DateTimeOffset.UtcNow.AddMilliseconds(700));

        Assert.Equal(CallOutcome.Timeout, result.Outcome);
        Assert.True(_handler.SawCancellation);
        // 700 ms deadline − 250 ms reserve ≈ 450 ms, far below the 10 s connection timeout.
        Assert.InRange(watch.ElapsedMilliseconds, 350, 1_200);
        Assert.True(_handler.Deadline < DateTimeOffset.UtcNow.AddMilliseconds(500));
    }

    [Fact]
    public async Task A_deadline_already_too_close_is_a_timeout_without_a_vendor_call()
    {
        var result = await Invoke(Verify, "300123456700003", deadline: DateTimeOffset.UtcNow.AddMilliseconds(100));

        Assert.Equal(CallOutcome.Timeout, result.Outcome);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task A_caller_that_cancels_cancels_the_vendor_call()
    {
        _handler.Answer = Hang;
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var result = await Invoke(Verify, "300123456700999", cancellationToken: caller.Token);

        Assert.Equal(CallOutcome.Timeout, result.Outcome);
        Assert.True(_handler.SawCancellation);
        Assert.Contains("caller gave up", result.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_disabled_connection_or_binding_is_disabled_without_a_vendor_call(bool connectionEnabled, bool bindingEnabled)
    {
        _config.ConnectionEnabled = connectionEnabled;
        _config.BindingEnabled = bindingEnabled;

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.Disabled, result.Outcome);
        Assert.NotNull(result.ErrorId);
        Assert.Equal(0, _handler.Calls);
        Assert.Equal(CallOutcome.Disabled, Assert.Single(_calls.Rows).Outcome);
    }

    [Fact]
    public async Task An_unbound_capability_is_not_configured()
    {
        _config.Bound = false;

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.NotConfigured, result.Outcome);
        Assert.Equal(0, _handler.Calls);
        // No connection: the row has none, at the default (metadata) level.
        Assert.Null(Assert.Single(_calls.Rows).ConnectionId);
    }

    [Fact]
    public async Task A_caller_not_in_the_allow_list_is_forbidden()
    {
        var result = await Invoke(Verify, "300123456700003", caller: "inventory-api");

        Assert.Equal(CallOutcome.Forbidden, result.Outcome);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task A_request_the_contract_refuses_is_invalid_without_a_vendor_call()
    {
        var result = await Invoke(Verify, "no spaces allowed");

        Assert.Equal(CallOutcome.Invalid, result.Outcome);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task Settings_that_no_longer_validate_are_not_configured()
    {
        _config.SettingsJson = """{"baseUrl":"not a url"}""";

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.NotConfigured, result.Outcome);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task The_circuit_opens_after_the_failures_and_then_no_vendor_call_is_made()
    {
        // No retry, so each call is one breaker sample; 2 failures of 2 calls open it.
        _config.Policy = FastPolicy with { MaxAttempts = 1, BreakerMinimumThroughput = 2, BreakerFailureRatioPercent = 50, BreakerBreakSeconds = 30 };
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.TransientFailure("HTTP 503"));

        Assert.Equal(CallOutcome.Unavailable, (await Invoke(Verify, "300123456700503")).Outcome);
        Assert.Equal(CallOutcome.Unavailable, (await Invoke(Verify, "300123456700503")).Outcome);
        var open = await Invoke(Verify, "300123456700503");

        Assert.Equal(CallOutcome.Unavailable, open.Outcome);
        Assert.Contains("circuit", open.Detail, StringComparison.Ordinal);
        Assert.Equal(2, _handler.Calls);
        Assert.Equal(Polly.CircuitBreaker.CircuitState.Open, Assert.Single(_resilience.States).Circuit);
    }

    [Fact]
    public async Task Business_answers_do_not_open_the_circuit()
    {
        _config.Policy = FastPolicy with { MaxAttempts = 1, BreakerMinimumThroughput = 2 };
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Rejected("REG-404", "Unknown"));

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(CallOutcome.Rejected, (await Invoke(Verify, "300123456789000")).Outcome);
        }

        Assert.Equal(4, _handler.Calls);
    }

    [Fact]
    public async Task Past_the_concurrency_limit_a_call_is_unavailable_without_waiting()
    {
        _config.Policy = FastPolicy with { ConcurrencyLimit = 1 };
        var release = new TaskCompletionSource();
        _handler.Answer = async (_, _, _) =>
        {
            await release.Task;
            return ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true });
        };

        var first = Invoke(Verify, "300123456700003");
        await WaitUntil(() => _handler.Calls == 1);
        var second = await Invoke(Verify, "300123456700004");
        release.SetResult();

        Assert.Equal(CallOutcome.Unavailable, second.Outcome);
        Assert.Contains("concurrency limit", second.Detail, StringComparison.Ordinal);
        Assert.Equal(CallOutcome.Success, (await first).Outcome);
    }

    [Fact]
    public async Task Past_the_rate_limit_a_call_is_unavailable()
    {
        _config.Policy = FastPolicy with { RateLimitPerSecond = 2 };

        var outcomes = new List<CallOutcome>();
        for (var i = 0; i < 3; i++)
        {
            outcomes.Add((await Invoke(Verify, "300123456700003")).Outcome);
        }

        Assert.Equal([CallOutcome.Success, CallOutcome.Success, CallOutcome.Unavailable], outcomes);
    }

    [Fact]
    public async Task A_connector_that_throws_is_unavailable()
    {
        _handler.Answer = (_, _, _) => throw new InvalidOperationException("bug");

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.Unavailable, result.Outcome);
        Assert.Equal(1, _handler.Calls);
    }

    [Fact]
    public async Task A_non_idempotent_operation_needs_a_key()
    {
        var result = await Invoke(Write, "300123456700003");

        Assert.Equal(CallOutcome.Invalid, result.Outcome);
        Assert.Contains("idempotency-key", result.Detail, StringComparison.Ordinal);
        Assert.Equal(0, _handler.Calls);
    }

    [Fact]
    public async Task A_repeated_key_gets_the_kept_reply_without_a_second_vendor_call()
    {
        _handler.Answer = (_, _, n) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true, LegalName = $"Call {n}" }));

        var first = await Invoke(Write, "300123456700003", key: "k-1");
        var again = await Invoke(Write, "300123456700003", key: "k-1");
        var other = await Invoke(Write, "300123456700003", key: "k-2");

        Assert.Equal(1, _handler.CallsWithKey("k-1"));
        Assert.True(again.Replayed);
        Assert.Equal((first.CallId, "Call 1"), (again.CallId, again.Value!.LegalName));
        Assert.False(other.Replayed);
        Assert.Equal("Call 2", other.Value!.LegalName);
        Assert.Equal("k-1", _handler.KeysSeen[0]); // the key reaches the vendor
    }

    [Fact]
    public async Task The_same_key_from_another_caller_is_another_call()
    {
        _callers.Callers["crm-api"] = new IntegrationCallerOptions.CallerEntry { Capabilities = [IntegrationCapabilities.PartyVerification] };

        await Invoke(Write, "300123456700003", key: "k-1");
        var other = await Invoke(Write, "300123456700003", key: "k-1", caller: "crm-api");

        Assert.False(other.Replayed);
        Assert.Equal(2, _handler.Calls);
    }

    [Fact]
    public async Task A_key_reused_with_another_request_is_invalid()
    {
        await Invoke(Write, "300123456700003", key: "k-1");
        var reused = await Invoke(Write, "300123456700004", key: "k-1");

        Assert.Equal(CallOutcome.Invalid, reused.Outcome);
        Assert.Equal(1, _handler.Calls);
    }

    [Fact]
    public async Task A_failed_write_releases_its_key_so_a_retry_runs_again_and_a_timeout_is_unsure()
    {
        _config.Policy = FastPolicy with { TimeoutMs = 200 };
        _handler.Answer = Hang;

        var timedOut = await Invoke(Write, "300123456700003", key: "k-1");
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true }));
        var retried = await Invoke(Write, "300123456700003", key: "k-1");

        Assert.Equal(CallOutcome.Timeout, timedOut.Outcome);
        Assert.True(timedOut.OutcomeUnknown); // not idempotent: the vendor may have done it
        Assert.Equal(CallOutcome.Success, retried.Outcome);
        Assert.False(retried.Replayed);
        Assert.Equal(2, _handler.CallsWithKey("k-1"));
    }

    [Fact]
    public async Task A_non_idempotent_operation_is_not_retried()
    {
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.TransientFailure("HTTP 503"));

        var result = await Invoke(Write, "300123456700003", key: "k-1");

        Assert.Equal(CallOutcome.Unavailable, result.Outcome);
        Assert.Equal(1, _handler.Calls);
    }

    [Fact]
    public async Task Masked_level_logs_bodies_with_the_tax_number_masked()
    {
        _config.LogLevel = CallLogLevel.Masked;
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true, LegalName = "Acme" }));

        await Invoke(Verify, "300123456700003");

        var row = Assert.Single(_calls.Rows);
        Assert.Contains("\"taxNumber\":\"***********0003\"", row.RequestPayload, StringComparison.Ordinal);
        Assert.DoesNotContain("300123456700003", row.RequestPayload, StringComparison.Ordinal);
        Assert.Contains("Acme", row.ResponsePayload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Metadata_level_logs_no_bodies_and_none_logs_no_row()
    {
        _config.LogLevel = CallLogLevel.Metadata;
        await Invoke(Verify, "300123456700003");
        var row = Assert.Single(_calls.Rows);
        Assert.Null(row.RequestPayload);
        Assert.Null(row.ResponsePayload);

        _config.LogLevel = CallLogLevel.None;
        await Invoke(Verify, "300123456700003");
        Assert.Single(_calls.Rows);
    }

    [Fact]
    public async Task A_calls_log_failure_does_not_change_the_reply()
    {
        _calls.Fail = true;

        var result = await Invoke(Verify, "300123456700003");

        Assert.Equal(CallOutcome.Success, result.Outcome);
    }

    [Fact]
    public async Task A_changed_policy_starts_a_fresh_breaker()
    {
        _config.Policy = FastPolicy with { MaxAttempts = 1, BreakerMinimumThroughput = 2 };
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.TransientFailure("HTTP 503"));
        await Invoke(Verify, "300123456700503");
        await Invoke(Verify, "300123456700503");

        _config.Policy = _config.Policy with { BreakerBreakSeconds = 60 };
        _handler.Answer = (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true }));

        Assert.Equal(CallOutcome.Success, (await Invoke(Verify, "300123456700003")).Outcome);
    }

    private Task<SyncResult<VerifyPartyResult>> Invoke(
        OperationInfo operation, string taxNumber, string caller = Caller, DateTimeOffset? deadline = null, string? key = null,
        CancellationToken cancellationToken = default)
    {
        var invoker = new SyncInvoker(
            _services, _config, new NoSecrets(), new Catalog(), new PlainHttpClients(), new IntegrationApplicationOptions { EnforceAllowedHosts = false },
            new StaticOptions(_callers), _resilience, _metrics, _calls, _idempotency, TimeProvider.System, NullLogger<SyncInvoker>.Instance);
        return invoker.InvokeAsync<VerifyRequest, VerifyPartyResult>(
            new SyncCall(operation, caller, deadline, key), new VerifyRequest { TaxNumber = taxNumber, CountryCode = "SA" }, cancellationToken);
    }

    private static async Task<ConnectorResult<VerifyPartyResult>> Hang(VerifyRequest request, CancellationToken cancellationToken, int attempt)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new UnreachableException();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting.");
            await Task.Delay(10);
        }
    }

    private sealed class ScriptedHandler : ISyncHandler<VerifyRequest, VerifyPartyResult>
    {
        private int _calls;

        public Func<VerifyRequest, CancellationToken, int, Task<ConnectorResult<VerifyPartyResult>>> Answer { get; set; } =
            (_, _, _) => Task.FromResult(ConnectorResult<VerifyPartyResult>.Success(new VerifyPartyResult { IsValid = true }));

        public int Calls => _calls;

        public bool SawCancellation { get; private set; }

        public DateTimeOffset? Deadline { get; private set; }

        public List<string?> KeysSeen { get; } = [];

        public int CallsWithKey(string key) => KeysSeen.Count(k => k == key);

        public async Task<ConnectorResult<VerifyPartyResult>> HandleAsync(VerifyRequest request, ConnectorContext context, CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _calls);
            Deadline = context.Deadline;
            lock (KeysSeen)
            {
                KeysSeen.Add(context.IdempotencyKey);
            }

            try
            {
                return await Answer(request, cancellationToken, n);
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

        public string SettingsJson { get; set; } = """{"baseUrl":"http://localhost:5099"}""";

        public CallLogLevel LogLevel { get; set; } = CallLogLevel.Metadata;

        public PolicyValues Policy { get; set; } = PolicyValues.Default;

        public Task<ConnectionConfig?> GetConnectionAsync(string connectionId, CancellationToken cancellationToken) =>
            Task.FromResult<ConnectionConfig?>(connectionId == ConnectionId
                ? new ConnectionConfig(ConnectionId, ConnectorId, ConnectionEnabled, SettingsJson, LogLevel, 1,
                    new Dictionary<string, PolicyValues> { [Verify.Id] = Policy, [Write.Id] = Policy })
                : null);

        public Task<BindingConfig?> GetBindingAsync(string capabilityId, CancellationToken cancellationToken) =>
            Task.FromResult(Bound && capabilityId == IntegrationCapabilities.PartyVerification
                ? new BindingConfig(capabilityId, ConnectionId, BindingEnabled, 1)
                : null);
    }

    private sealed class Catalog : IConnectorCatalog
    {
        private static readonly ConnectorDescriptor Descriptor = new MockPartnerConnector().Descriptor with
        {
            Id = ConnectorId,
            Operations = [Verify.Id, Write.Id],
        };

        public IReadOnlyList<ConnectorDescriptor> Connectors => [Descriptor];

        public ConnectorDescriptor? Find(string connectorId) => connectorId == ConnectorId ? Descriptor : null;
    }

    private sealed class FakeCallLog : ICallLog
    {
        public List<Call> Rows { get; } = [];

        public bool Fail { get; set; }

        public Task WriteAsync(Call call, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("database down");
            }

            lock (Rows)
            {
                Rows.Add(call);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryIdempotency : IIdempotencyStore
    {
        private readonly Dictionary<string, (string Fingerprint, IdempotentResponse? Response)> _keys = [];

        public Task<IdempotencyClaim> ClaimAsync(string keyHash, string fingerprint, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                if (!_keys.TryGetValue(keyHash, out var entry))
                {
                    _keys[keyHash] = (fingerprint, null);
                    return Task.FromResult(IdempotencyClaim.Claimed);
                }

                if (entry.Fingerprint != fingerprint)
                {
                    return Task.FromResult(IdempotencyClaim.Mismatch);
                }

                return Task.FromResult(entry.Response is null ? IdempotencyClaim.InProgress : new IdempotencyClaim(IdempotencyClaimStatus.Completed, entry.Response));
            }
        }

        public Task CompleteAsync(string keyHash, IdempotentResponse response, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                _keys[keyHash] = (_keys[keyHash].Fingerprint, response);
            }

            return Task.CompletedTask;
        }

        public Task ReleaseAsync(string keyHash, CancellationToken cancellationToken)
        {
            lock (_keys)
            {
                _keys.Remove(keyHash);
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
