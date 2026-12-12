using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;

namespace Workflow.Infrastructure.Workers;

/// <summary>Periodically samples committed rows. A Prometheus scrape never holds a connection or waits for Oracle.</summary>
internal sealed class WorkflowMetricsCollector(IServiceScopeFactory scopes, TimeProvider time, ILogger<WorkflowMetricsCollector> logger) : BackgroundService
{
    private readonly Meter _meter = new("Company.Workflow");
    private sealed record Snapshot(Measurement<long>[] Cases, Measurement<long>[] Jobs, Measurement<double>[] JobAge,
        Measurement<double>[] TaskWait, Measurement<long>[] Allocations, long Incidents, long Overdue, long Kept, double TimerLag);
    private volatile Snapshot _current = new([], [], [], [], [], 0, 0, 0, 0);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _meter.CreateObservableGauge("workflow.cases", () => _current.Cases.AsEnumerable());
        _meter.CreateObservableGauge("workflow.jobs.backlog", () => _current.Jobs.AsEnumerable());
        _meter.CreateObservableGauge("workflow.jobs.oldest", () => _current.JobAge.AsEnumerable(), "s");
        _meter.CreateObservableGauge("workflow.tasks.oldest", () => _current.TaskWait.AsEnumerable(), "s");
        _meter.CreateObservableGauge("workflow.tasks.allocated", () => _current.Allocations.AsEnumerable());
        _meter.CreateObservableGauge("workflow.incidents.open", () => _current.Incidents);
        _meter.CreateObservableGauge("workflow.tasks.overdue", () => _current.Overdue);
        _meter.CreateObservableGauge("workflow.messages.kept", () => _current.Kept);
        _meter.CreateObservableGauge("workflow.timers.lag", () => _current.TimerLag, "s");
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        do
        {
            try
            {
                await SampleAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Unable to refresh Workflow metrics");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SampleAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var now = time.GetUtcNow().UtcDateTime;
        var cases = await db.Cases.GroupBy(c => new { c.DefinitionKey, c.Status })
            .Select(g => new { g.Key.DefinitionKey, g.Key.Status, Count = g.LongCount() }).ToListAsync(ct);
        var jobs = await db.Jobs.Where(j => j.Status == WorkJobStatus.Ready || j.Status == WorkJobStatus.Waiting || j.Status == WorkJobStatus.Leased)
            .GroupBy(j => j.JobType).Select(g => new { Type = g.Key, Count = g.LongCount(), Oldest = g.Min(j => j.CreatedAt) }).ToListAsync(ct);
        var tasks = await db.Tasks.Where(t => t.QueueCode != null && t.Status == WorkTaskStatus.Ready)
            .GroupBy(t => new { t.DefinitionKey, t.QueueCode }).Select(g => new { g.Key.DefinitionKey, g.Key.QueueCode, Oldest = g.Min(t => t.CreatedAt) }).ToListAsync(ct);
        var held = await db.Tasks.Where(t => t.QueueCode != null && t.Status == WorkTaskStatus.Reserved)
            .GroupBy(t => new { t.DefinitionKey, t.QueueCode }).Select(g => new { g.Key.DefinitionKey, g.Key.QueueCode, Count = g.LongCount() }).ToListAsync(ct);
        var incidents = await db.Incidents.LongCountAsync(i => i.Status == IncidentStatus.Open, ct);
        var overdue = await db.Tasks.LongCountAsync(t => t.DueAt <= now && (t.Status == WorkTaskStatus.Ready || t.Status == WorkTaskStatus.Reserved), ct);
        var kept = await db.KeptMessages.LongCountAsync(m => m.ExpiresAt > now, ct);
        var firstDue = await db.Timers.Where(t => t.Status == TimerStatus.Pending && t.DueAt <= now).MinAsync(t => (DateTime?)t.DueAt, ct);
        _current = new(
            [.. cases.Select(c => new Measurement<long>(c.Count, Tag("definition", c.DefinitionKey), Tag("status", c.Status.ToString())))],
            [.. jobs.Select(j => new Measurement<long>(j.Count, Tag("type", j.Type)))],
            [.. jobs.Select(j => new Measurement<double>((now - j.Oldest).TotalSeconds, Tag("type", j.Type)))],
            [.. tasks.Select(t => new Measurement<double>((now - t.Oldest).TotalSeconds, Tag("definition", t.DefinitionKey), Tag("queue", t.QueueCode)))],
            [.. held.Select(t => new Measurement<long>(t.Count, Tag("definition", t.DefinitionKey), Tag("queue", t.QueueCode)))],
            incidents, overdue, kept, firstDue.HasValue ? (now - firstDue.Value).TotalSeconds : 0);
    }

    private static KeyValuePair<string, object?> Tag(string name, string? value) => new(name, value);

    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }
}
