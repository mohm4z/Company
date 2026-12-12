using Integration.Application.Features.Maintenance;
using Integration.Domain.AsyncRequests;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.InboundMessages;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I9 (docs/plans/INTEGRATION-PLAN.md §10 "Retention"): the purge use cases of Integration.Worker's jobs against the real
/// INTEGRATION schema (EfIntegrationRetention). Rows are stamped 400 days back and the purge asks for 365, so nothing of
/// other tests or of the development data is ever in reach; young rows (300 days) and unfinished ones stay.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class RetentionLiveTests(LiveStack stack)
{
    private const int Days = 365;

    [IntegrationLiveFact]
    public async Task Old_calls_finished_requests_and_handled_messages_go_with_their_actions_young_and_unfinished_ones_stay()
    {
        var now = DateTime.UtcNow;
        var old = now.AddDays(-400);
        var young = now.AddDays(-300);
        var tag = Guid.NewGuid().ToString("N")[..10];

        var oldCalls = Enumerable.Range(0, 5).Select(_ => Call(old, tag)).ToList();
        var youngCall = Call(young, tag);

        var succeeded = Request(old, tag);
        succeeded.Succeed("{}", old);
        var failed = Request(old, tag);
        failed.Fail("rejected", old);
        var cancelled = Request(old, tag);
        Assert.True(cancelled.Cancel(old).IsSuccess);
        var waiting = Request(old, tag);
        // A day ahead: no worker may attempt it before the cleanup below (its caller has no results topic).
        waiting.ScheduleRetry(now.AddDays(1), old);
        var youngSucceeded = Request(young, tag);
        youngSucceeded.Succeed("{}", young);

        var processed = Inbound(old, tag);
        processed.Processed("party-verification", old);
        var mappingFailed = Inbound(old, tag);
        mappingFailed.Fail("ERR-OLD1", "bad body", old);
        var received = Inbound(old, tag);
        var youngProcessed = Inbound(young, tag);
        youngProcessed.Processed("party-verification", young);

        try
        {
            await using (var scope = stack.A.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                db.AddRange(oldCalls);
                db.Add(youngCall);
                db.AddRange(succeeded, failed, cancelled, waiting, youngSucceeded);
                db.AddRange(processed, mappingFailed, received, youngProcessed);
                db.Add(AsyncRequestAction.Record(failed.Id, "Replay", "Failed", old));
                db.Add(InboundMessageAction.Record(mappingFailed.Id, "Replay", "Failed", old));
                await db.SaveChangesAsync();
            }

            RetentionResult calls, history;
            await using (var scope = stack.A.Services.CreateAsyncScope())
            {
                // Batch 2: several batches per step, each its own commit.
                calls = (await scope.ServiceProvider.GetRequiredService<PurgeCallsCommandHandler>().Handle(new PurgeCallsCommand(Days, 2), null, default)).Value;
                history = (await scope.ServiceProvider.GetRequiredService<PurgeHistoryCommandHandler>().Handle(new PurgeHistoryCommand(Days, 2), null, default)).Value;
            }

            await using (var scope = stack.A.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                var callIds = await db.Calls.Where(c => c.Operation == "it-retention." + tag).Select(c => c.Id).ToListAsync();
                var requestIds = await db.AsyncRequests.Where(r => r.Caller == "it-retention-" + tag).Select(r => r.Id).ToListAsync();
                var messageIds = await db.InboundMessages.Where(m => m.PartnerId == "it-retention-" + tag).Select(m => m.Id).ToListAsync();
                var requestActions = await db.Set<AsyncRequestAction>().CountAsync(a => a.RequestId == failed.Id);
                var messageActions = await db.Set<InboundMessageAction>().CountAsync(a => a.ReceiptId == mappingFailed.Id);

                Assert.Equal([youngCall.Id], callIds);
                Assert.Equal(new[] { waiting.Id, youngSucceeded.Id }.Order(), requestIds.Order());
                Assert.Equal(new[] { received.Id, youngProcessed.Id }.Order(), messageIds.Order());
                Assert.Equal((0, 0), (requestActions, messageActions));
                // Only this test's rows are 365+ days old, so the counts are exactly ours.
                Assert.Equal(5, calls.Deleted["calls"]);
                Assert.Equal((3L, 2L), (history.Deleted["async-requests"], history.Deleted["inbound-messages"]));
                Console.WriteLine($"[I9] retention: calls {calls.Deleted["calls"]} deleted (1 young kept); async requests {history.Deleted["async-requests"]} deleted "
                    + $"(WaitingRetry and young kept); inbound {history.Deleted["inbound-messages"]} deleted (Received and young kept); actions 0 left");
            }
        }
        finally
        {
            // Whatever the purge kept on purpose, and everything if an assertion failed (the compose workers would pick it up).
            await using var scope = stack.A.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
            var requests = db.AsyncRequests.Where(r => r.Caller == "it-retention-" + tag).Select(r => r.Id);
            var messages = db.InboundMessages.Where(m => m.PartnerId == "it-retention-" + tag).Select(m => m.Id);
            await db.Set<AsyncRequestAction>().Where(a => requests.Contains(a.RequestId)).ExecuteDeleteAsync();
            await db.Set<InboundMessageAction>().Where(a => messages.Contains(a.ReceiptId)).ExecuteDeleteAsync();
            await db.Calls.Where(c => c.Operation == "it-retention." + tag).ExecuteDeleteAsync();
            await db.AsyncRequests.Where(r => r.Caller == "it-retention-" + tag).ExecuteDeleteAsync();
            await db.InboundMessages.Where(m => m.PartnerId == "it-retention-" + tag).ExecuteDeleteAsync();
        }
    }

    private static Call Call(DateTime at, string tag) =>
        Domain.Calls.Call.Record(Guid.NewGuid(), CallDirection.Sync, "it-retention." + tag, "mockpartner", "sales-api", CallOutcome.Success, 12, at);

    private static AsyncRequest Request(DateTime at, string tag) =>
        AsyncRequest.Receive(Guid.NewGuid(), "crm.upsert-customer", "it-retention-" + tag, "{}", null, null, ordered: false, null, at);

    private static InboundMessage Inbound(DateTime at, string tag) =>
        InboundMessage.Receive(Guid.NewGuid(), "it-retention-" + tag, "party-verification.revoked", Guid.NewGuid().ToString("N"), "{}", null, at);
}
