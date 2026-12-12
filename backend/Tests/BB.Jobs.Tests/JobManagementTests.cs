using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using BB.Jobs.History;
using BB.Jobs.Management;

namespace BB.Jobs.Tests;

public enum Colour
{
    Red,
    Green,
}

/// <param name="Count">Required: no default.</param>
public sealed record RichInput(
    [property: Range(1, 50)] int Count,
    [property: StringLength(10, MinimumLength = 2)] string Name = "ab",
    Colour Colour = Colour.Green,
    DateTimeOffset? From = null,
    decimal Ratio = 0.5m,
    Guid? Tenant = null,
    string? Note = null);

/// <summary>The management API's own rules, without a database (the endpoints are covered on Oracle).</summary>
public sealed class JobManagementTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Input_fields_describe_types_defaults_ranges_and_required()
    {
        var fields = JobInputSchema.Describe(typeof(RichInput)).ToDictionary(f => f.Name);

        Assert.Equal(["count", "name", "colour", "from", "ratio", "tenant", "note"], JobInputSchema.Describe(typeof(RichInput)).Select(f => f.Name));
        Assert.Equal(("integer", true, false, (double?)1, (double?)50), (fields["count"].Type, fields["count"].Required, fields["count"].Nullable, fields["count"].Minimum, fields["count"].Maximum));
        Assert.Null(fields["count"].Default);
        Assert.Equal(("string", false, 2, 10, "ab"), (fields["name"].Type, fields["name"].Required, fields["name"].MinLength, fields["name"].MaxLength, fields["name"].Default?.GetString()));
        Assert.Equal(["Red", "Green"], fields["colour"].AllowedValues);
        Assert.Equal("Green", fields["colour"].Default?.GetString());
        Assert.Equal(("string", "date-time", true), (fields["from"].Type, fields["from"].Format, fields["from"].Nullable));
        Assert.Equal(("number", 0.5m), (fields["ratio"].Type, fields["ratio"].Default!.Value.GetDecimal()));
        Assert.Equal(("string", "uuid"), (fields["tenant"].Type, fields["tenant"].Format));
        Assert.Equal((false, true), (fields["note"].Required, fields["note"].Nullable));
    }

    [Fact]
    public void Operator_input_is_read_strictly_with_errors_keyed_by_field()
    {
        var (input, errors) = JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "NAME": "xyz" }"""));
        Assert.Empty(errors);
        Assert.Equal(new RichInput(5, "xyz"), input);

        Assert.Equal(["input.count"], JobInputSchema.Read(typeof(RichInput), null).Errors.Keys);
        Assert.Equal(["input.count"], JobInputSchema.Read(typeof(RichInput), Json("{}")).Errors.Keys);
        Assert.Contains("between 1 and 50", JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 51 }""")).Errors["input.count"][0], StringComparison.Ordinal);
        Assert.Contains("integer", JobInputSchema.Read(typeof(RichInput), Json("""{ "count": "5" }""")).Errors["input.count"][0], StringComparison.Ordinal);
        Assert.Contains("integer", JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 1.5 }""")).Errors["input.count"][0], StringComparison.Ordinal);
        Assert.Equal(["input.name"], JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "name": "x" }""")).Errors.Keys);
        Assert.Equal(["input.name"], JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "name": null }""")).Errors.Keys);
        Assert.Equal(["input.extra"], JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "extra": 1 }""")).Errors.Keys);
        Assert.Equal(["input"], JobInputSchema.Read(typeof(RichInput), Json("[]")).Errors.Keys);
        Assert.Empty(JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "note": null, "tenant": null }""")).Errors);
        Assert.Equal(["input.colour"], JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "colour": true }""")).Errors.Keys);
        Assert.Equal(["input.colour"], JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "colour": 0 }""")).Errors.Keys);
        Assert.Equal(Colour.Red, ((RichInput)JobInputSchema.Read(typeof(RichInput), Json("""{ "count": 5, "colour": "Red" }""")).Input!).Colour);
    }

    [Fact]
    public void A_scheduled_run_whose_time_has_passed_is_shown_as_queued()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var due = Run(JobRunState.Scheduled, now.AddSeconds(-1), now);
        var later = Run(JobRunState.Scheduled, now.AddMinutes(1), now);

        Assert.Equal(JobRunState.Queued, JobRunStates.Effective(due, now));
        Assert.Equal(JobRunState.Scheduled, JobRunStates.Effective(later, now));
        Assert.Equal(JobRunState.Running, JobRunStates.Effective(Run(JobRunState.Running, null, now), now));

        var queued = JobRunStates.IsAny([JobRunState.Queued], now).Compile();
        var scheduled = JobRunStates.IsAny([JobRunState.Scheduled], now).Compile();
        Assert.True(queued(due));
        Assert.False(queued(later));
        Assert.True(scheduled(later));
        Assert.False(scheduled(due));
        Assert.True(JobRunStates.IsAny([JobRunState.Running, JobRunState.Scheduled], now).Compile()(later));
        Assert.True(JobRunStates.IsAny([], now).Compile()(due));
    }

    [Fact]
    public void Attempts_come_from_the_events()
    {
        var t = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var attempts = JobRunAttempts.From(
        [
            Event(t, JobRunState.Queued, 0),
            Event(t.AddSeconds(1), JobRunState.Running, 1),
            Event(t.AddSeconds(2), JobRunState.Scheduled, 1, "Retry attempt 1 of 3: The file is not there.", "AAAA-BBBB"),
            Event(t.AddSeconds(3), JobRunState.Running, 2),
            Event(t.AddSeconds(9), JobRunState.Running, 3),
            Event(t.AddSeconds(10), JobRunState.Failed, 3, "The job failed.", "CCCC-DDDD"),
            Event(t.AddSeconds(11), JobRunState.Queued, 3, "Retried by someone"),
            Event(t.AddSeconds(12), JobRunState.Running, 4),
        ]);

        Assert.Equal(
            [
                new JobRunAttemptDto(1, t.AddSeconds(1), t.AddSeconds(2), JobRunState.Failed, "AAAA-BBBB", "The file is not there."),
                new JobRunAttemptDto(2, t.AddSeconds(3), t.AddSeconds(9), null, null, null),
                new JobRunAttemptDto(3, t.AddSeconds(9), t.AddSeconds(10), JobRunState.Failed, "CCCC-DDDD", "The job failed."),
                new JobRunAttemptDto(4, t.AddSeconds(12), null, JobRunState.Running, null, null),
            ],
            attempts);
        Assert.Empty(JobRunAttempts.From([Event(t, JobRunState.Scheduled, 0), Event(t, JobRunState.Cancelled, 0)]));
    }

    private static JobRun Run(JobRunState state, DateTime? scheduledFor, DateTime now)
    {
        var change = new JobStateChange("1", "test.a.b", JobTrigger.Scheduled, Guid.NewGuid(), "{}", null, now.AddMinutes(-5), state, now.AddMinutes(-5), null, ScheduledForUtc: scheduledFor);
        var run = JobRun.Create(change);
        run.Apply(change, now);
        return run;
    }

    private static JobRunEvent Event(DateTime at, JobRunState state, int attempt, string? reason = null, string? errorId = null) =>
        new("1", at, state, attempt, reason, errorId);
}
