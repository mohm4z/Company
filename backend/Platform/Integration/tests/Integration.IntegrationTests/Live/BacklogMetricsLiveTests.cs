using System.Diagnostics.Metrics;
using Integration.Domain.AsyncRequests;
using Integration.Domain.InboundMessages;
using Integration.Infrastructure.Async;
using Integration.Infrastructure.Invocation;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Phase I9 (docs/plans/INTEGRATION-PLAN.md §15): the worker's backlog gauges count the real INTEGRATION tables —
/// <c>integration_async_pending{operation,state}</c> per open state (0 for a state with no rows) and
/// <c>integration_inbound_failed_current</c>.
/// </summary>
[Collection(LiveCollection.Name)]
public sealed class BacklogMetricsLiveTests(LiveStack stack)
{
    [IntegrationLiveFact]
    public async Task The_gauges_count_open_async_requests_per_state_and_failed_inbound_messages()
    {
        var now = DateTime.UtcNow;
        var operation = "it-backlog." + Guid.NewGuid().ToString("N")[..10];
        var failed = AsyncRequest.Receive(Guid.NewGuid(), operation, "it-backlog", "{}", null, null, ordered: false, null, now);
        failed.Fail("rejected", now);
        var paused = AsyncRequest.Receive(Guid.NewGuid(), operation, "it-backlog", "{}", null, null, ordered: false, null, now);
        paused.Pause(null, "binding off", now.AddMinutes(5), now);
        var done = AsyncRequest.Receive(Guid.NewGuid(), operation, "it-backlog", "{}", null, null, ordered: false, null, now);
        done.Succeed("{}", now);
        var inbound = InboundMessage.Receive(Guid.NewGuid(), "it-backlog", "party-verification.revoked", Guid.NewGuid().ToString("N"), "{}", null, now);
        inbound.Fail("ERR-BACKLOG", "bad body", now);

        var metrics = stack.A.Services.GetRequiredService<IntegrationMetrics>();
        var monitor = new IntegrationBacklogMonitor(stack.A.Services.GetRequiredService<IServiceScopeFactory>(), metrics, NullLogger<IntegrationBacklogMonitor>.Instance);
        try
        {
            await monitor.CountAsync(default);
            var before = Read().InboundFailed;

            await using (var scope = stack.A.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
                db.AddRange(failed, paused, done);
                db.Add(inbound);
                await db.SaveChangesAsync();
            }

            await monitor.CountAsync(default);
            var (pending, inboundFailed) = Read();

            Assert.Equal(
                new Dictionary<string, long> { ["Pending"] = 0, ["WaitingRetry"] = 0, ["Paused"] = 1, ["Failed"] = 1 },
                pending.Where(p => p.Operation == operation).ToDictionary(p => p.State, p => p.Value));
            Assert.True(inboundFailed >= before + 1, $"{inboundFailed} after, {before} before");
            Console.WriteLine($"[I9] backlog gauges: {operation} Paused 1, Failed 1, Pending 0, WaitingRetry 0 (Succeeded not counted); inbound Failed {before} -> {inboundFailed}");
        }
        finally
        {
            await using var scope = stack.A.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
            await db.AsyncRequests.Where(r => r.OperationId == operation).ExecuteDeleteAsync();
            await db.InboundMessages.Where(m => m.PartnerId == "it-backlog").ExecuteDeleteAsync();
        }
    }

    private static (List<(string Operation, string State, long Value)> Pending, long InboundFailed) Read()
    {
        var pending = new List<(string, string, long)>();
        long inboundFailed = -1;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == IntegrationMetrics.MeterName && instrument.Name is "integration.async.pending" or "integration.inbound.failed.current")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (instrument.Name == "integration.inbound.failed.current")
            {
                inboundFailed = value;
                return;
            }

            var labels = tags.ToArray().ToDictionary(t => t.Key, t => (string)t.Value!);
            pending.Add((labels["operation"], labels["state"], value));
        });
        listener.Start();
        listener.RecordObservableInstruments();
        return (pending, inboundFailed);
    }
}
