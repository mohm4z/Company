using System.ComponentModel.DataAnnotations;
using BB.Jobs.Definitions;
using BB.Jobs.Diagnostics;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace BB.Jobs.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md J8: <c>&lt;service&gt;.diagnostics.fail</c> fails the first attempts on purpose and then
/// succeeds; it exists in Development (and a test stage that asks for it), <b>never in Production</b>.
/// </summary>
public sealed class DiagnosticJobTests
{
    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Staging", null, false)]
    [InlineData("Staging", true, true)]
    [InlineData("Staging", false, false)]
    [InlineData("Production", null, false)]
    [InlineData("Production", false, false)]
    public void It_is_registered_in_Development_or_when_a_test_stage_asks_for_it(string environment, bool? enabled, bool registered)
    {
        var registry = Registry(environment, enabled);

        Assert.Equal(registered, registry.TryGet("test.diagnostics.fail", out _));
        // The other definitions do not depend on it.
        Assert.True(registry.TryGet("test.jobs.history-purge", out _));
    }

    [Fact]
    public void Production_never_has_it_and_asking_for_it_there_stops_the_start()
    {
        Assert.False(JobDiagnostics.IsEnabled(new TestEnvironment(Environments.Production), new JobDiagnosticsSettings()));

        var exception = Assert.Throws<InvalidOperationException>(() => Registry(Environments.Production, enabled: true));

        Assert.Contains("Jobs:Diagnostics:Enabled", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Production", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Its_definition_is_on_demand_concurrent_and_retried_twice()
    {
        Assert.True(Registry("Development", null).TryGet(PlatformJobs.DiagnosticFailId("test"), out var definition));

        Assert.Equal("test.diagnostics.fail", definition.Id);
        Assert.Equal(JobKind.OnDemand, definition.Kind);
        Assert.Null(definition.Cron);
        Assert.True(definition.AllowConcurrent);
        Assert.True(definition.ManualRun);
        Assert.Equal(2, definition.Retries);
        Assert.Equal([5], definition.RetryDelaysSeconds);
        Assert.False(string.IsNullOrWhiteSpace(definition.NameAr));
        Assert.False(string.IsNullOrWhiteSpace(definition.DescriptionAr));
        // Concurrent: no JOB_LOCK row, so a service's migrations need nothing for it.
        Assert.DoesNotContain("test.diagnostics.fail", PlatformJobs.LockNames("test", [definition]));
    }

    [Theory]
    [InlineData(3, 1, true)]
    [InlineData(3, 3, true)]
    [InlineData(3, 4, false)]
    [InlineData(0, 1, false)]
    [InlineData(1, 2, false)]
    public async Task Attempts_up_to_FailTimes_fail_with_a_safe_message_and_the_next_succeeds(int failTimes, int attempt, bool fails)
    {
        var context = Context(attempt);
        var job = new DiagnosticFailJob(NullLogger<DiagnosticFailJob>.Instance);
        var input = new DiagnosticFailInput(FailTimes: failTimes, Message: "  Forced by the J8 check  ");

        var run = job.ExecuteAsync(input, context, CancellationToken.None);

        if (fails)
        {
            var error = await Assert.ThrowsAsync<JobFailedException>(() => run);
            Assert.Equal($"Forced by the J8 check (attempt {attempt}; attempts 1-{failTimes} fail on purpose).", error.Message);
        }
        else
        {
            await run;
        }

        Assert.Equal((DiagnosticFailJob.Step, 0L, 0L), (context.LastProgress!.Step, context.LastProgress.Done, context.LastProgress.Total));
    }

    [Fact]
    public async Task A_duration_reports_progress_every_second_and_stops_on_cancel()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
        var context = Context(attempt: 1, cancel.Token);
        var job = new DiagnosticFailJob(NullLogger<DiagnosticFailJob>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            job.ExecuteAsync(new DiagnosticFailInput(FailTimes: 0, DurationSeconds: 60), context, cancel.Token));

        Assert.Equal(DiagnosticFailJob.Step, context.LastProgress!.Step);
        Assert.InRange(context.LastProgress.Done, 1, 3);
        Assert.Equal(60, context.LastProgress.Total);
    }

    [Theory]
    [InlineData(-1, 0, null)]
    [InlineData(21, 0, null)]
    [InlineData(1, -1, null)]
    [InlineData(1, 601, null)]
    [InlineData(1, 0, 201)]
    public void The_input_has_limits(int failTimes, int durationSeconds, int? messageLength)
    {
        var input = new DiagnosticFailInput(failTimes, messageLength is null ? null : new string('x', messageLength.Value), durationSeconds);

        Assert.False(Validator.TryValidateObject(input, new ValidationContext(input), [], validateAllProperties: true));
        Assert.Equal(new DiagnosticFailInput(3, null, 0), new DiagnosticFailInput());
    }

    private static JobContext Context(int attempt, CancellationToken cancellationToken = default) =>
        new("test", "7", "test.diagnostics.fail", JobTrigger.Manual, attempt, Guid.NewGuid(), null, TimeProvider.System,
            TimeSpan.Zero, null, cancellationToken);

    private static JobDefinitionRegistry Registry(string environment, bool? enabled)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = environment });
        if (enabled is not null)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:Diagnostics:Enabled"] = enabled.Value ? "true" : "false" });
        }

        builder.AddPlatformJobs<EmptyDbContext>("test");
        using var services = builder.Services.BuildServiceProvider();
        return services.GetRequiredService<JobDefinitionRegistry>();
    }

    private sealed class EmptyDbContext(DbContextOptions<EmptyDbContext> options) : DbContext(options);

    private sealed class TestEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
