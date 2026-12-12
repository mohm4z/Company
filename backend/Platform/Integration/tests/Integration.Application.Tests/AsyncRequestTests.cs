using Integration.Application.Features.AsyncRequests;
using Integration.Contracts.Messaging;
using Integration.Domain.AsyncRequests;
using Integration.Domain.AsyncRequests.Enums;
using Integration.Domain.Connections;
using Integration.Infrastructure.Async;
using Integration.Domain.Errors;

namespace Integration.Application.Tests;

/// <summary>
/// The states of an async request (docs/plans/INTEGRATION-PLAN.md §8): pause is not an attempt; replay only from Failed, with a
/// new round of attempts and the same request id; cancel only before the end; the result message per final state; the
/// back-off between attempts.
/// </summary>
public sealed class AsyncRequestTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_received_request_is_pending_and_due_now()
    {
        var request = New();

        Assert.Equal(AsyncRequestState.Pending, request.State);
        Assert.Equal(Now, request.NextAttemptAtUtc);
        Assert.Equal(0, request.Attempts);
    }

    [Fact]
    public void A_pause_is_not_an_attempt_and_ends_the_lease()
    {
        var request = New();

        request.Pause("crm-1", "Connection 'crm-1' is disabled.", Now.AddSeconds(5), Now);

        Assert.Equal(AsyncRequestState.Paused, request.State);
        Assert.Equal(0, request.Attempts);
        Assert.Equal(Now.AddSeconds(5), request.NextAttemptAtUtc);
        Assert.Null(request.LeaseToken);
    }

    [Fact]
    public void Replay_runs_a_failed_request_again_with_a_new_round_and_keeps_the_attempt_count()
    {
        var request = New();
        for (var i = 0; i < 3; i++)
        {
            request.RecordAttempt("crm-1", Guid.NewGuid(), "Unavailable", "E", "503", Now);
        }

        request.Fail(null, Now);
        Assert.Equal(3, request.RoundAttempts);

        var replayed = request.Replay(Now.AddMinutes(1));

        Assert.True(replayed.IsSuccess);
        Assert.Equal(AsyncRequestState.Pending, request.State);
        Assert.Equal(3, request.Attempts);
        Assert.Equal(0, request.RoundAttempts);
        Assert.Null(request.CompletedAtUtc);
        Assert.Equal(Now.AddMinutes(1), request.NextAttemptAtUtc);
    }

    [Theory]
    [InlineData(AsyncRequestState.Pending)]
    [InlineData(AsyncRequestState.Succeeded)]
    [InlineData(AsyncRequestState.Cancelled)]
    public void Replay_in_any_other_state_is_a_conflict(AsyncRequestState state)
    {
        var request = InState(state);

        var replayed = request.Replay(Now);

        Assert.True(replayed.IsFailure);
        Assert.Equal(IntegrationErrorCodes.AsyncRequest.State.Wrong.Code, replayed.Errors[0].Code);
        Assert.Equal(state, request.State);
    }

    [Theory]
    [InlineData(AsyncRequestState.Pending, true)]
    [InlineData(AsyncRequestState.WaitingRetry, true)]
    [InlineData(AsyncRequestState.Paused, true)]
    [InlineData(AsyncRequestState.Succeeded, false)]
    [InlineData(AsyncRequestState.Failed, false)]
    [InlineData(AsyncRequestState.Cancelled, false)]
    public void Cancel_only_before_the_end(AsyncRequestState state, bool allowed)
    {
        var request = InState(state);

        var cancelled = request.Cancel(Now);

        Assert.Equal(allowed, cancelled.IsSuccess);
        Assert.Equal(allowed ? AsyncRequestState.Cancelled : state, request.State);
    }

    [Fact]
    public void Each_final_state_has_its_result_message()
    {
        var succeeded = New();
        succeeded.RecordAttempt("crm-1", Guid.NewGuid(), "Success", null, null, Now);
        succeeded.Succeed("""{"crmCustomerId":"CRM-1"}""", Now);
        var message = AsyncResults.For(succeeded);
        Assert.Equal((AsyncOutcomes.Succeeded, """{"crmCustomerId":"CRM-1"}""", (string?)null), (message.Outcome, message.Payload, message.ErrorId));
        Assert.Equal("customer-7", message.CorrelationId);

        var rejected = New();
        rejected.RecordAttempt("crm-1", Guid.NewGuid(), "Rejected", "E9", "crm.refused: no", Now);
        rejected.Fail("crm.refused", Now);
        Assert.Equal((AsyncOutcomes.Rejected, "crm.refused", "E9"), (AsyncResults.For(rejected).Outcome, AsyncResults.For(rejected).RejectionCode, AsyncResults.For(rejected).ErrorId));

        var failed = New();
        failed.Fail(null, Now);
        Assert.Equal(AsyncOutcomes.Failed, AsyncResults.For(failed).Outcome);
        Assert.Null(AsyncResults.For(failed).Payload);

        var cancelled = New();
        cancelled.Cancel(Now);
        Assert.Equal(AsyncOutcomes.Cancelled, AsyncResults.For(cancelled).Outcome);

        Assert.Throws<InvalidOperationException>(() => AsyncResults.For(New()));
    }

    [Fact]
    public void The_results_topic_is_the_callers_service()
    {
        var options = new IntegrationAsyncOptions();

        Assert.Equal("integration.results.sales.v1", options.ResultsTopicFor("sales-api"));
        Assert.Equal("integration.results.billing.v1", options.ResultsTopicFor("billing-worker"));
        Assert.Equal("integration.results.crm.v1", options.ResultsTopicFor("crm"));
    }

    [Fact]
    public void The_back_off_doubles_from_the_first_delay_up_to_the_maximum_with_jitter()
    {
        var policy = PolicyValues.Default with { RetryInitialDelayMs = 30_000, RetryMaxDelayMs = 3_600_000 };
        var noJitter = new Random(1);

        Assert.Equal(30, AsyncRequestProcessor.Backoff(policy, 1, 0).TotalSeconds);
        Assert.Equal(60, AsyncRequestProcessor.Backoff(policy, 2, 0).TotalSeconds);
        Assert.Equal(240, AsyncRequestProcessor.Backoff(policy, 4, 0).TotalSeconds);
        Assert.Equal(3_600, AsyncRequestProcessor.Backoff(policy, 12, 0).TotalSeconds);
        Assert.Equal(3_600, AsyncRequestProcessor.Backoff(policy, 1_000, 0).TotalSeconds);

        for (var i = 0; i < 200; i++)
        {
            Assert.InRange(AsyncRequestProcessor.Backoff(policy, 2, 0.2, noJitter).TotalSeconds, 48, 72);
        }
    }

    private static AsyncRequest New() =>
        AsyncRequest.Receive(Guid.NewGuid(), "crm.upsert-customer", "sales-api", "{}", "customer-7", "customer-7", true, null, Now);

    private static AsyncRequest InState(AsyncRequestState state)
    {
        var request = New();
        switch (state)
        {
            case AsyncRequestState.WaitingRetry:
                request.ScheduleRetry(Now.AddSeconds(30), Now);
                break;
            case AsyncRequestState.Paused:
                request.Pause("crm-1", "off", Now.AddSeconds(5), Now);
                break;
            case AsyncRequestState.Succeeded:
                request.Succeed("{}", Now);
                break;
            case AsyncRequestState.Failed:
                request.Fail(null, Now);
                break;
            case AsyncRequestState.Cancelled:
                request.Cancel(Now);
                break;
        }

        return request;
    }
}
