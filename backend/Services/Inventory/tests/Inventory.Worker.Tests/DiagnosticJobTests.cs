using BB.Jobs.Definitions;
using Microsoft.Extensions.DependencyInjection;

namespace Inventory.Worker.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md J8: <c>inventory.diagnostics.fail</c>, the job that fails on purpose, is in the Development
/// worker only. A Production worker never has it, and asking for it there stops the start.
/// </summary>
public sealed class DiagnosticJobTests
{
    private const string DiagnosticId = "inventory.diagnostics.fail";

    [Fact]
    public async Task The_Development_worker_has_the_diagnostic_job()
    {
        await using var host = WorkerTestHost.Build();

        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();
        Assert.True(registry.TryGet(DiagnosticId, out var definition));
        Assert.Equal(JobKind.OnDemand, definition.Kind);
        Assert.True(definition.AllowConcurrent);
    }

    [Fact]
    public async Task A_Production_worker_never_has_it()
    {
        await using var host = WorkerTestHost.Build(environment: "Production");

        var registry = host.Services.GetRequiredService<JobDefinitionRegistry>();
        Assert.False(registry.TryGet(DiagnosticId, out _));
        Assert.DoesNotContain(registry.Definitions, definition => definition.Id.Contains(".diagnostics.", StringComparison.Ordinal));
        Assert.Equal(["inventory.jobs.history-purge", "inventory.messaging.purge"], registry.Definitions.Select(d => d.Id).Order().ToArray());
    }

    [Fact]
    public void A_Production_worker_that_asks_for_it_does_not_start()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WorkerTestHost.Build(new() { ["Jobs:Diagnostics:Enabled"] = "true" }, environment: "Production"));

        Assert.Contains("Jobs:Diagnostics:Enabled", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_test_stage_has_it_only_when_it_asks()
    {
        await using (var plain = WorkerTestHost.Build(environment: "Staging"))
        {
            Assert.False(plain.Services.GetRequiredService<JobDefinitionRegistry>().TryGet(DiagnosticId, out _));
        }

        await using var asked = WorkerTestHost.Build(new() { ["Jobs:Diagnostics:Enabled"] = "true" }, environment: "Staging");
        Assert.True(asked.Services.GetRequiredService<JobDefinitionRegistry>().TryGet(DiagnosticId, out _));
    }
}
