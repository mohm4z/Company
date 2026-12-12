using BB.Infrastructure.Jobs;
using BB.Jobs;
using BB.Jobs.Definitions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Inventory.Infrastructure.Jobs;
using Inventory.Infrastructure.Persistence;
using Inventory.Worker.Jobs;

namespace Inventory.Worker.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md §6, §7, D12, D13: what Inventory.Worker runs and what it must not. The container is the
/// real one (<see cref="InventoryWorkerHost.AddInventoryWorker"/>), validated on build.
/// </summary>
public sealed class JobWiringTests
{
    [Fact]
    public async Task The_worker_container_is_complete_and_creates_the_purge_job()
    {
        await using var host = WorkerTestHost.Build();

        await using var scope = host.Services.CreateAsyncScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PurgeMessagesJob>());
    }

    [Fact]
    public async Task The_worker_has_the_messaging_purge_and_the_history_purge()
    {
        await using var host = WorkerTestHost.Build();
        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();

        Assert.Equal("inventory", registry.ServiceName);
        // Development: the diagnostic job too (DiagnosticJobTests); the two purges are the recurring ones.
        Assert.Equal(["inventory.diagnostics.fail", "inventory.jobs.history-purge", "inventory.messaging.purge"], registry.Definitions.Select(d => d.Id).Order().ToArray());
        Assert.Equal(["inventory.jobs.history-purge", "inventory.messaging.purge"], registry.Recurring.Select(d => d.Id).Order().ToArray());

        Assert.True(registry.TryGet(InventoryJobs.PurgeMessagesId, out var purge));
        Assert.Equal(JobKind.Recurring, purge.Kind);
        Assert.Equal("15 2 * * *", purge.Cron);
        Assert.Equal("UTC", purge.TimeZone);
        Assert.Equal("Purge processed messages", purge.Name);
        Assert.Equal("حذف الرسائل المعالجة", purge.NameAr);
        Assert.False(string.IsNullOrWhiteSpace(purge.Description));
        Assert.False(string.IsNullOrWhiteSpace(purge.DescriptionAr));
        Assert.False(purge.AllowConcurrent);
        Assert.True(purge.ManualRun);
        Assert.Equal(JobDefinition.DefaultQueue, purge.Queue);
        Assert.Equal(TimeSpan.FromHours(1), purge.Timeout);
        Assert.True(host.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(PurgeMessagesJob)));
    }

    [Fact]
    public async Task An_environment_can_move_the_schedule()
    {
        await using var host = WorkerTestHost.Build(new()
        {
            ["Jobs:Definitions:inventory.messaging.purge:Cron"] = "*/5 * * * *",
            ["Jobs:Definitions:inventory.messaging.purge:TimeZone"] = "Asia/Riyadh",
        });

        Assert.True(host.Services.GetRequiredService<JobDefinitionRegistry>().TryGet(InventoryJobs.PurgeMessagesId, out var purge));
        Assert.Equal("*/5 * * * *", purge.Cron);
        Assert.Equal("Asia/Riyadh", purge.TimeZone);
    }

    [Fact]
    public async Task Every_non_concurrent_job_has_its_JOB_LOCK_row_in_the_Inventory_model()
    {
        await using var host = WorkerTestHost.Build();
        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

        // The design-time model carries the seed rows the migrations insert.
        var model = db.GetService<IDesignTimeModel>().Model;
        var seeded = model.FindEntityType(typeof(JobLock))!.GetSeedData().Select(row => (string)row[nameof(JobLock.Name)]!).Order().ToArray();
        var needed = PlatformJobs.LockNames("inventory", registry.Definitions).Order().ToArray();

        Assert.Equal(needed, seeded);
        Assert.Equal(needed, InventoryJobs.LockNames.Order().ToArray());
        Assert.Equal(["inventory.jobs.history-purge", "inventory.messaging.purge"], needed);
        foreach (var table in new[] { "JOB_RUNS", "JOB_RUN_EVENTS", "JOB_SCHEDULES", "JOB_LOCK" })
        {
            Assert.Contains(model.GetEntityTypes(), entity => entity.GetTableName() == table && entity.GetSchema() == InventoryDbContext.Schema);
        }
    }

    [Fact]
    public async Task The_worker_publishes_the_outbox_and_runs_jobs_but_consumes_and_declares_nothing()
    {
        await using var host = WorkerTestHost.Build();
        // Registrations, not instances: creating every hosted service would build the Hangfire server.
        var hosted = host.Registrations
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType())
            .OfType<Type>()
            .ToList();
        var names = hosted.Select(type => type.Name).ToList();

        // Internal types of the building blocks: checked by name.
        Assert.Contains(hosted, type => type.Name == "OutboxPublisher`1" && type.GenericTypeArguments.SequenceEqual([typeof(InventoryDbContext)]));
        // Registered as a singleton and hosted through a factory.
        Assert.Contains(host.Registrations, d => d.ServiceType.Name == "RecurringJobRegistrar");
        // D12: no Kafka consumer of Inventory's business topics (and so no consumer-lag monitor) in the worker.
        Assert.DoesNotContain("InventoryWarehouseEventsConsumer", names);
        Assert.DoesNotContain("KafkaConsumerLagMonitor", names);
        // D13: Inventory.Api alone publishes the permissions manifest and the realtime topics.
        Assert.DoesNotContain("ManifestPublisher", names);
        Assert.DoesNotContain("RealtimeTopicManifestPublisher", names);
    }

    [Fact]
    public async Task Every_endpoint_is_public_health_or_needs_a_permission()
    {
        await using var host = WorkerTestHost.Build();

        // Maps /health and /health/ready and runs VerifyEveryEndpointRequiresAPermission, as Program.cs does.
        host.App.UseInventoryWorker();
    }
}
