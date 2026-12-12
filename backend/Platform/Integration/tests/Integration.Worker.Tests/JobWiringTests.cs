using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using BB.Infrastructure.Jobs;
using BB.Jobs;
using BB.Jobs.Definitions;
using Integration.Application.Features.Maintenance;
using Integration.Application.Permissions;
using Integration.Infrastructure.Jobs;
using Integration.Infrastructure.Persistence;
using Integration.Worker.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Worker.Tests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md §10 "Retention", D21, phase I9: Integration.Worker is the job server of Integration's purges
/// (BB.Jobs on the INTEGRATION schema) and keeps everything it ran before (the async consumer, the pumps, the outbox).
/// The container is the real one (<see cref="IntegrationWorkerHost.AddIntegrationWorker"/>), validated on build.
/// </summary>
public sealed class JobWiringTests
{
    [Fact]
    public async Task The_worker_container_is_complete_and_creates_every_purge_job()
    {
        await using var host = WorkerTestHost.Build();
        await using var scope = host.Services.CreateAsyncScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PurgeCallsJob>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PurgeHistoryJob>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<PurgeMessagesJob>());
    }

    [Fact]
    public async Task The_worker_has_the_three_purges_and_the_run_history_purge_at_their_own_times()
    {
        await using var host = WorkerTestHost.Build();
        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();

        Assert.Equal("integration", registry.ServiceName);
        Assert.Equal(
            ["integration.calls.purge", "integration.history.purge", "integration.jobs.history-purge", "integration.messaging.purge"],
            registry.Recurring.Select(d => d.Id).Order().ToArray());
        // Development adds the diagnostic job, never Production (BB.Jobs, J8).
        Assert.Contains(registry.Definitions, d => d.Id == "integration.diagnostics.fail");

        var expected = new Dictionary<string, string>
        {
            [IntegrationJobs.PurgeCallsId] = "45 2 * * *",
            [IntegrationJobs.PurgeHistoryId] = "0 3 * * *",
            [IntegrationJobs.PurgeMessagesId] = "15 3 * * *",
        };
        foreach (var (id, cron) in expected)
        {
            Assert.True(registry.TryGet(id, out var definition), id);
            Assert.Equal((JobKind.Recurring, cron, "UTC", false, true), (definition.Kind, definition.Cron, definition.TimeZone, definition.AllowConcurrent, definition.ManualRun));
            Assert.False(string.IsNullOrWhiteSpace(definition.NameAr), id);
            Assert.False(string.IsNullOrWhiteSpace(definition.DescriptionAr), id);
            Assert.Equal(TimeSpan.FromHours(1), definition.Timeout);
        }
    }

    [Fact]
    public async Task Production_has_no_diagnostic_job()
    {
        await using var host = WorkerTestHost.Build(environment: "Production");

        Assert.DoesNotContain(host.Services.GetRequiredService<JobDefinitionRegistry>().Definitions, d => d.Id == "integration.diagnostics.fail");
    }

    [Fact]
    public async Task Every_non_concurrent_job_has_its_JOB_LOCK_row_and_the_job_tables_are_in_INTEGRATION()
    {
        await using var host = WorkerTestHost.Build();
        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();
        await using var scope = host.Services.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>().GetService<IDesignTimeModel>().Model;

        var seeded = model.FindEntityType(typeof(JobLock))!.GetSeedData().Select(row => (string)row[nameof(JobLock.Name)]!).Order().ToArray();
        var needed = PlatformJobs.LockNames("integration", registry.Definitions).Order().ToArray();
        Assert.Equal(needed, seeded);
        Assert.Equal(needed, IntegrationJobs.LockNames.Order().ToArray());
        foreach (var table in new[] { "JOB_RUNS", "JOB_RUN_EVENTS", "JOB_SCHEDULES", "JOB_SUBMISSIONS", "JOB_LOCK" })
        {
            Assert.Contains(model.GetEntityTypes(), entity => entity.GetTableName() == table && entity.GetSchema() == IntegrationDbContext.Schema);
        }
    }

    [Fact]
    public async Task The_worker_keeps_its_pumps_and_outbox_and_declares_nothing()
    {
        await using var host = WorkerTestHost.Build();
        var names = host.Registrations
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => (d.ImplementationType ?? d.ImplementationInstance?.GetType())?.Name)
            .OfType<string>()
            .ToList();

        Assert.Contains("OutboxPublisher`1", names);
        Assert.Contains(host.Registrations, d => d.ServiceType.Name == "RecurringJobRegistrar");
        Assert.Contains("AsyncRequestPump", names);
        Assert.Contains("InboundPump", names);
        Assert.Contains("IntegrationBacklogMonitor", names);
        // Integration.Api alone publishes the permissions manifest (Integration.Jobs.* included).
        Assert.DoesNotContain("ManifestPublisher", names);
    }

    [Fact]
    public async Task Every_endpoint_is_public_health_or_needs_a_permission_and_jobs_need_Integration_Jobs()
    {
        await using var host = WorkerTestHost.Build();
        // Runs VerifyEveryEndpointRequiresAPermission, as Program.cs does.
        host.App.UseIntegrationWorker();

        var jobs = ((IEndpointRouteBuilder)host.App).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/jobs/", StringComparison.Ordinal) == true)
            .ToList();
        Assert.Equal(10, jobs.Count);
        foreach (var endpoint in jobs)
        {
            var method = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Single();
            Assert.Equal(
                method == "GET" ? [IntegrationJobPermissions.JobsView, IntegrationJobPermissions.JobsManage] : [IntegrationJobPermissions.JobsManage],
                endpoint.GetRequiredPermissions());
        }
    }

    [Fact]
    public async Task A_request_without_a_token_gets_401_and_the_OpenAPI_document_is_the_jobs_one()
    {
        await using var host = WorkerTestHost.Build(testServer: true);
        host.App.UseIntegrationWorker();
        await host.App.StartAsync();
        using var client = host.App.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/jobs/integration/summary", UriKind.Relative))).StatusCode);
        using var post = new HttpRequestMessage(HttpMethod.Post, "/jobs/integration/definitions/integration.calls.purge/runs")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        post.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(post)).StatusCode);

        var document = await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative));
        Assert.Contains("\"Integration jobs\"", document, StringComparison.Ordinal);
        Assert.Contains("/jobs/{service}/definitions/{id}/runs", document, StringComparison.Ordinal);
    }

    [Fact]
    public void Inputs_default_to_the_plan_s_retention_and_map_to_their_commands()
    {
        Assert.Equal(new PurgeCallsCommand(30, 1000), PurgeCallsJob.ToCommand(new PurgeCallsInput()));
        Assert.Equal(new PurgeHistoryCommand(90, 500), PurgeHistoryJob.ToCommand(new PurgeHistoryInput()));
        Assert.Equal(new PurgeMessagesCommand(7, 1000), PurgeMessagesJob.ToCommand(new PurgeMessagesInput()));
        Assert.Equal(new PurgeCallsCommand(45, 10), PurgeCallsJob.ToCommand(new PurgeCallsInput(45, 10)));
    }

    [Theory]
    [InlineData(typeof(PurgeCallsInput))]
    [InlineData(typeof(PurgeHistoryInput))]
    [InlineData(typeof(PurgeMessagesInput))]
    public void Input_ranges_are_the_use_case_s_ranges(Type input)
    {
        var ranges = input.GetProperties().ToDictionary(p => p.Name, p => p.GetCustomAttribute<RangeAttribute>()!);

        Assert.Equal((RetentionLimits.MinOlderThanDays, RetentionLimits.MaxOlderThanDays), ((int)ranges["OlderThanDays"].Minimum, (int)ranges["OlderThanDays"].Maximum));
        Assert.Equal((RetentionLimits.MinBatchSize, RetentionLimits.MaxBatchSize), ((int)ranges["BatchSize"].Minimum, (int)ranges["BatchSize"].Maximum));
    }
}
