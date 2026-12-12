using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Tests.Support;

namespace BB.Jobs.Tests;

/// <summary>Progress throttling (§7 "Progress") and the input rules.</summary>
public sealed class JobContextAndInputTests
{
    [Fact]
    public async Task Progress_is_written_at_most_once_per_interval_and_the_last_report_at_the_end()
    {
        var clock = new ManualTimeProvider();
        var written = new List<JobProgress>();
        var context = new JobContext("test", "7", "test.a.one", JobTrigger.Manual, 1, Guid.NewGuid(), null, clock,
            TimeSpan.FromSeconds(2), (progress, _) => { written.Add(progress); return Task.CompletedTask; }, CancellationToken.None);

        await context.ReportProgressAsync("items", 1, 10);
        clock.Advance(TimeSpan.FromSeconds(0.5));
        await context.ReportProgressAsync("items", 2, 10);
        clock.Advance(TimeSpan.FromSeconds(0.5));
        await context.ReportProgressAsync("items", 3, 10);

        Assert.Equal([1L], written.Select(p => p.Done));

        clock.Advance(TimeSpan.FromSeconds(1.5));
        await context.ReportProgressAsync("items", 4, 10);
        await context.ReportProgressAsync("items", 5, 10, flush: true);
        await context.ReportProgressAsync("items", 6, 10);
        await context.FlushProgressAsync(CancellationToken.None);
        await context.FlushProgressAsync(CancellationToken.None);

        Assert.Equal([1L, 4L, 5L, 6L], written.Select(p => p.Done));
        Assert.Equal(new JobProgress("items", 6, 10, clock.GetUtcNow().UtcDateTime), context.LastProgress);
    }

    [Fact]
    public async Task A_detached_context_keeps_progress_in_memory()
    {
        var context = JobContext.Detached("test.a.one");

        await context.ReportProgressAsync(null, 42);

        Assert.Equal("test", context.ServiceName);
        Assert.Equal(42, context.LastProgress!.Done);
        Assert.Null(context.LastProgress.Total);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => context.ReportProgressAsync(null, -1));
    }

    [Fact]
    public void Inputs_are_stored_as_camel_case_json_and_read_back_with_their_defaults()
    {
        Assert.Equal("{}", JobInput.Serialize(typeof(WorkInput), null));
        Assert.Equal("""{"items":7,"delayMs":10,"failTimes":0,"safeFailure":false}""", JobInput.Serialize(typeof(WorkInput), new WorkInput(Items: 7)));

        var input = Assert.IsType<WorkInput>(JobInput.Deserialize(typeof(WorkInput), """{"Items":4,"newerField":"ignored"}"""));
        Assert.Equal(new WorkInput(Items: 4), input);
        Assert.Equal(new WorkInput(), JobInput.Deserialize(typeof(WorkInput), null));
    }

    [Fact]
    public void Inputs_of_the_wrong_type_out_of_range_or_too_long_are_refused()
    {
        Assert.Contains("must be a WorkInput", Assert.Throws<JobInputException>(() => JobInput.Serialize(typeof(WorkInput), new WaitInput())).Message, StringComparison.Ordinal);
        Assert.Contains("Items", Assert.Throws<JobInputException>(() => JobInput.Serialize(typeof(WorkInput), new WorkInput(Items: -1))).Message, StringComparison.Ordinal);
        Assert.Contains("at most 4000", Assert.Throws<JobInputException>(() => JobInput.Serialize(typeof(TextInput), new TextInput(new string('x', 4000)))).Message, StringComparison.Ordinal);
    }

    public sealed record TextInput(string Text = "");

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
