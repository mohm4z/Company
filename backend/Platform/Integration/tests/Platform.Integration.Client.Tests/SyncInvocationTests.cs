using BB.Domain;
using BB.Domain.Errors;
using BB.Grpc;
using Google.Protobuf;
using BB.Observability.Errors;
using BB.Security.ServiceTokens;
using Grpc.Core;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Errors;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Platform.Integration.Client.Tests;

/// <summary>
/// The caller's side of docs/plans/INTEGRATION-PLAN.md §7: a reply's <see cref="CallInfo"/> and a failed call's gRPC status
/// both become one <see cref="IntegrationResult{T}"/>; the idempotency key and the deadline are sent; Integration down
/// is Unavailable with an error id; <see cref="IntegrationResultHttpExtensions.ToProblem{T}"/> maps outcomes to HTTP.
/// </summary>
public sealed class SyncInvocationTests
{
    private static readonly OperationInfo Verify = IntegrationOperations.Get(IntegrationOperations.PartyVerificationVerify);

    private static readonly OperationInfo Write = new("party-verification.test-write", IntegrationCapabilities.PartyVerification, OperationMode.Sync, Idempotent: false);

    private CallOptions _sent;

    [Fact]
    public async Task A_success_reply_carries_the_value_and_no_error_id()
    {
        var result = await Invoke(Verify, Reply(Outcome.Success, new VerifyPartyResult { IsValid = true, LegalName = "Acme" }, callId: "c-1"));

        Assert.True(result.IsSuccess);
        Assert.Equal("Acme", result.Value!.LegalName);
        Assert.Equal("c-1", result.CallId);
        Assert.Null(result.ErrorId);
    }

    [Theory]
    [InlineData(Outcome.Rejected, IntegrationOutcome.Rejected)]
    [InlineData(Outcome.Invalid, IntegrationOutcome.Invalid)]
    [InlineData(Outcome.Disabled, IntegrationOutcome.Disabled)]
    [InlineData(Outcome.NotConfigured, IntegrationOutcome.NotConfigured)]
    [InlineData(Outcome.Unavailable, IntegrationOutcome.Unavailable)]
    [InlineData(Outcome.Timeout, IntegrationOutcome.Timeout)]
    [InlineData(Outcome.Unspecified, IntegrationOutcome.Unavailable)]
    public async Task Every_business_outcome_maps_with_integrations_error_id(Outcome outcome, IntegrationOutcome expected)
    {
        var result = await Invoke(Verify, Reply(outcome, null, callId: "c-2", errorId: "AB12-CD34", rejection: ("REG-404", "Unknown")));

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.Value);
        Assert.Equal(("c-2", "AB12-CD34"), (result.CallId, result.ErrorId));
        if (expected == IntegrationOutcome.Rejected)
        {
            Assert.Equal(new IntegrationRejection("REG-404", "Unknown"), result.Rejection);
        }
        else
        {
            Assert.Null(result.Rejection);
        }
    }

    [Fact]
    public async Task A_success_without_a_result_is_unavailable_with_a_new_error_id()
    {
        var result = await Invoke(Verify, Reply(Outcome.Success, null));

        Assert.Equal(IntegrationOutcome.Unavailable, result.Outcome);
        Assert.NotNull(result.ErrorId);
    }

    [Theory]
    [InlineData(StatusCode.InvalidArgument, IntegrationOutcome.Invalid)]
    [InlineData(StatusCode.DeadlineExceeded, IntegrationOutcome.Timeout)]
    [InlineData(StatusCode.PermissionDenied, IntegrationOutcome.Forbidden)]
    [InlineData(StatusCode.Unauthenticated, IntegrationOutcome.Forbidden)]
    [InlineData(StatusCode.Unavailable, IntegrationOutcome.Unavailable)]
    [InlineData(StatusCode.Internal, IntegrationOutcome.Unavailable)]
    [InlineData(StatusCode.ResourceExhausted, IntegrationOutcome.Unavailable)]
    public async Task Every_grpc_status_maps_to_an_outcome_with_the_trailer_ids(StatusCode status, IntegrationOutcome expected)
    {
        var trailers = new Metadata { { IntegrationMetadata.ErrorIdTrailer, "TR41-LER0" }, { IntegrationMetadata.CallIdTrailer, "c-3" } };

        var result = await Invoke(Verify, Fail(new RpcException(new Status(status, "boom"), trailers)));

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(("c-3", "TR41-LER0"), (result.CallId, result.ErrorId));
        Assert.False(result.OutcomeUnknown); // a read: nothing to be unsure about
    }

    [Fact]
    public async Task A_failure_without_trailers_gets_an_error_id_made_here()
    {
        var result = await Invoke(Verify, Fail(new RpcException(new Status(StatusCode.Unavailable, "no pod"))));

        Assert.Equal(IntegrationOutcome.Unavailable, result.Outcome);
        Assert.Matches("^[0-9A-Z]{4}-[0-9A-Z]{4}$", result.ErrorId);
        Assert.Null(result.CallId);
    }

    [Fact]
    public async Task A_write_that_times_out_is_marked_unsure()
    {
        var result = await Invoke(Write, Fail(new RpcException(new Status(StatusCode.DeadlineExceeded, "late"))), new InvokeOptions { IdempotencyKey = "k-1" });

        Assert.Equal(IntegrationOutcome.Timeout, result.Outcome);
        Assert.True(result.OutcomeUnknown);
    }

    [Fact]
    public async Task A_write_without_a_key_is_refused_before_any_call()
    {
        var called = false;
        await Assert.ThrowsAsync<ArgumentException>(() => Invocation().InvokeAsync<VerifyRequest, VerifyResponse, VerifyPartyResult>(
            Write, new VerifyRequest(), new InvokeOptions(), (_, _) =>
            {
                called = true;
                return Reply(Outcome.Success, null)(new VerifyRequest(), default);
            }, Read, CancellationToken.None));
        Assert.False(called);
    }

    [Fact]
    public async Task The_key_is_sent_as_metadata_and_the_capability_timeout_as_the_deadline()
    {
        var before = DateTime.UtcNow;
        await Invoke(Write, Reply(Outcome.Success, new VerifyPartyResult()), new InvokeOptions { IdempotencyKey = "k-9" },
            new IntegrationClientOptions { Timeouts = { [IntegrationCapabilities.PartyVerification] = TimeSpan.FromSeconds(3) } });

        Assert.Equal("k-9", _sent.Headers!.GetValue(IntegrationMetadata.IdempotencyKey));
        Assert.InRange(_sent.Deadline!.Value, before.AddSeconds(2.5), DateTime.UtcNow.AddSeconds(3.5));
    }

    [Fact]
    public async Task Without_a_timeout_the_deadline_is_left_to_bb_grpc()
    {
        await Invoke(Verify, Reply(Outcome.Success, new VerifyPartyResult()));

        Assert.Null(_sent.Deadline);
        Assert.Null(_sent.Headers!.GetValue(IntegrationMetadata.IdempotencyKey));
    }

    [Fact]
    public async Task A_cancelled_caller_gets_an_operation_cancelled_exception()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Invocation().InvokeAsync<VerifyRequest, VerifyResponse, VerifyPartyResult>(
            Verify, new VerifyRequest(), new InvokeOptions(), Fail(new RpcException(new Status(StatusCode.Cancelled, "cancelled"))), Read, cancelled.Token));
    }

    [Fact]
    public async Task Integration_down_is_unavailable_with_an_error_id()
    {
        // The real registration (BB.Grpc channel, service token, retry) against a port nobody listens on.
        using var provider = RealClient("http://127.0.0.1:1");
        var client = provider.GetRequiredService<IIntegrationClient>();

        var result = await client.PartyVerification.VerifyAsync(new VerifyRequest { TaxNumber = "300123456700003" }, CancellationToken.None);

        Assert.Equal(IntegrationOutcome.Unavailable, result.Outcome);
        Assert.NotNull(result.ErrorId);
        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData(IntegrationOutcome.Rejected, StatusCodes.Status422UnprocessableEntity)]
    [InlineData(IntegrationOutcome.Timeout, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(IntegrationOutcome.Disabled, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(IntegrationOutcome.NotConfigured, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(IntegrationOutcome.Unavailable, StatusCodes.Status503ServiceUnavailable)]
    [InlineData(IntegrationOutcome.Invalid, StatusCodes.Status500InternalServerError)]
    [InlineData(IntegrationOutcome.Forbidden, StatusCodes.Status500InternalServerError)]
    public void ToProblem_maps_each_outcome_with_its_ids(IntegrationOutcome outcome, int status)
    {
        var problem = new IntegrationResult<VerifyPartyResult>
        {
            Outcome = outcome,
            ErrorId = "AB12-CD34",
            CallId = "c-1",
            Rejection = outcome == IntegrationOutcome.Rejected ? new IntegrationRejection("REG-404", "Unknown") : null,
        }.ToProblem();

        Assert.Equal(status, problem.StatusCode);
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions["errorId"]);
        Assert.Equal("c-1", problem.ProblemDetails.Extensions["callId"]);
        Assert.Equal(outcome.ToString(), problem.ProblemDetails.Extensions["outcome"]);
        var expected = outcome switch
        {
            IntegrationOutcome.Rejected => PlatformErrorCodes.Dependency.Rejected,
            IntegrationOutcome.Invalid or IntegrationOutcome.Forbidden => PlatformErrorCodes.Unexpected,
            _ => PlatformErrorCodes.Dependency.Unavailable,
        };
        Assert.Equal(expected.Code, Assert.Single((IEnumerable<string>)problem.ProblemDetails.Extensions["codes"]!));
        var detail = Assert.Single((IEnumerable<ErrorDetail>)problem.ProblemDetails.Extensions["details"]!);
        Assert.Equal(expected.Code, detail.Code);
        if (outcome == IntegrationOutcome.Rejected)
        {
            // The vendor's code is support data in params, never our code or the message (plan D15).
            Assert.Equal("REG-404", detail.Params!["vendorCode"]);
            Assert.DoesNotContain("REG-404", problem.ProblemDetails.Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_refusal_keeps_integrations_ITG_code_up_to_the_problem()
    {
        var status = GrpcErrors.ToRpcStatus([CallOutcomeErrors.Of(CallOutcome.Rejected, "REG-404", "AB12-CD34")]);

        var result = await Invoke(Verify, Reply(Outcome.Rejected, null, callId: "c-5", errorId: "AB12-CD34", rejection: ("REG-404", "Unknown"), errorStatus: status));

        Assert.Equal(IntegrationOutcome.Rejected, result.Outcome);
        Assert.Equal((IntegrationErrorCodes.Call.Rejected.Code, "AB12-CD34"), (result.Error!.Code, result.Error.ErrorId));
        var problem = result.ToProblem();
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, problem.StatusCode);
        Assert.Equal(IntegrationErrorCodes.Call.Rejected.Code, Assert.Single((IEnumerable<string>)problem.ProblemDetails.Extensions["codes"]!));
        var detail = Assert.Single((IEnumerable<ErrorDetail>)problem.ProblemDetails.Extensions["details"]!);
        Assert.Equal("REG-404", detail.Params!["vendorCode"]);
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions["errorId"]);
    }

    [Fact]
    public async Task An_unavailable_partner_keeps_integrations_ITG_code_up_to_the_problem()
    {
        var status = GrpcErrors.ToRpcStatus([CallOutcomeErrors.Of(CallOutcome.Unavailable, errorId: "AB12-CD34")]);

        var result = await Invoke(Verify, Reply(Outcome.Unavailable, null, callId: "c-6", errorId: "AB12-CD34", errorStatus: status));

        var problem = result.ToProblem();
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
        Assert.Equal(IntegrationErrorCodes.Call.Unavailable.Code, Assert.Single((IEnumerable<string>)problem.ProblemDetails.Extensions["codes"]!));
        Assert.Equal("AB12-CD34", problem.ProblemDetails.Extensions["errorId"]);
    }

    [Fact]
    public async Task Forbidden_keeps_its_SEC_code_on_the_result_but_the_problem_is_a_500()
    {
        var trailers = new Metadata { { IntegrationMetadata.ErrorIdTrailer, "TR41-LER0" } };
        var exception = Result.Failure(CallOutcomeErrors.Of(CallOutcome.Forbidden, errorId: "TR41-LER0")).ToRpcException(trailers);

        var result = await Invoke(Verify, Fail(exception));

        Assert.Equal(IntegrationOutcome.Forbidden, result.Outcome);
        Assert.Equal(IntegrationErrorCodes.Call.Forbidden.Code, result.Error!.Code);
        // The caller's own configuration is wrong, never the user's input (plan §8).
        var problem = result.ToProblem();
        Assert.Equal(StatusCodes.Status500InternalServerError, problem.StatusCode);
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, Assert.Single((IEnumerable<string>)problem.ProblemDetails.Extensions["codes"]!));
    }

    [Fact]
    public void ToProblem_refuses_a_success() =>
        Assert.Throws<InvalidOperationException>(() =>
            new IntegrationResult<VerifyPartyResult> { Outcome = IntegrationOutcome.Success, Value = new VerifyPartyResult() }.ToProblem());

    private Task<IntegrationResult<VerifyPartyResult>> Invoke(
        OperationInfo operation, Func<VerifyRequest, CallOptions, AsyncUnaryCall<VerifyResponse>> call, InvokeOptions? options = null,
        IntegrationClientOptions? clientOptions = null) =>
        Invocation(clientOptions).InvokeAsync<VerifyRequest, VerifyResponse, VerifyPartyResult>(
            operation, new VerifyRequest { TaxNumber = "300123456700003" }, options ?? new InvokeOptions(),
            (request, callOptions) =>
            {
                _sent = callOptions;
                return call(request, callOptions);
            },
            Read, CancellationToken.None);

    private static SyncInvocation Invocation(IntegrationClientOptions? options = null) =>
        new(new StaticOptions(options ?? new IntegrationClientOptions()), TimeProvider.System, NullLogger<SyncInvocation>.Instance);

    private static (CallInfo? Info, VerifyPartyResult? Result) Read(VerifyResponse response) => (response.Info, response.Result);

    private static Func<VerifyRequest, CallOptions, AsyncUnaryCall<VerifyResponse>> Reply(
        Outcome outcome, VerifyPartyResult? result, string callId = "", string errorId = "", (string Code, string Message)? rejection = null,
        Google.Rpc.Status? errorStatus = null)
    {
        var info = new CallInfo { Outcome = outcome, CallId = callId, ErrorId = errorId };
        if (errorStatus is not null)
        {
            info.ErrorStatus = errorStatus.ToByteString();
        }

        if (rejection is { } r)
        {
            info.Rejection = new Rejection { Code = r.Code, Message = r.Message };
        }

        var response = new VerifyResponse { Info = info, Result = result };
        return (_, _) => Call(Task.FromResult(response));
    }

    private static Func<VerifyRequest, CallOptions, AsyncUnaryCall<VerifyResponse>> Fail(RpcException exception) =>
        (_, _) => Call(Task.FromException<VerifyResponse>(exception));

    private static AsyncUnaryCall<VerifyResponse> Call(Task<VerifyResponse> response) =>
        new(response, Task.FromResult(new Metadata()), () => Status.DefaultSuccess, () => [], () => { });

    private static ServiceProvider RealClient(string address)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Grpc:Clients:integration:Address"] = address,
            // A refused connection must arrive before the connect timeout, or the attempt is a connect timeout (still
            // UNAVAILABLE and retried, but the deadline may end the retries first: Timeout). Linux refuses a closed
            // loopback port at once; Windows retries the SYN and refuses after about 2 s, more than the default 1 s.
            ["Grpc:Clients:integration:Timeout"] = "00:00:08",
            ["Grpc:Clients:integration:ConnectTimeout"] = "00:00:04",
            ["ServiceClient:ClientId"] = "sales-api",
            ["ServiceClient:ClientSecret"] = "test-secret",
            ["ServiceClient:TokenEndpoint"] = "http://127.0.0.1:1/connect/token",
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = "Development", ApplicationName = "Platform.Integration.Client.Tests" });
        services.AddPlatformIntegrationClient(configuration);
        services.AddSingleton<IServiceTokenProvider>(new FixedToken());
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    private sealed class FixedToken : IServiceTokenProvider
    {
        public ValueTask<string> GetTokenAsync(string audience, string scope, CancellationToken cancellationToken = default) => ValueTask.FromResult("test-token");
    }

    private sealed class StaticOptions(IntegrationClientOptions value) : IOptionsMonitor<IntegrationClientOptions>
    {
        public IntegrationClientOptions CurrentValue => value;

        public IntegrationClientOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<IntegrationClientOptions, string?> listener) => null;
    }
}
