using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using BB.Application.Messaging;
using BB.Jobs.Execution;
using Microsoft.Extensions.Logging.Abstractions;
using Inventory.Application.Abstractions;
using Inventory.Application.Features.Maintenance.Commands.PurgeMessages;
using Inventory.Infrastructure.Jobs;
using Inventory.Worker.Jobs;

namespace Inventory.Worker.Tests;

/// <summary>
/// <c>inventory.messaging.purge</c>: its stored input (JSON, web defaults as the dispatcher reads it) maps to the use case's
/// command, its ranges are the command's, and the use case's progress becomes the run's progress.
/// </summary>
public sealed class InputMappingTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void An_empty_input_takes_the_command_defaults()
    {
        var input = JsonSerializer.Deserialize<PurgeMessagesInput>("{}", Web)!;

        Assert.Equal(new PurgeMessagesCommand(), PurgeMessagesJob.ToCommand(input));
        Assert.Equal(new PurgeMessagesCommand(7, 1000), PurgeMessagesJob.ToCommand(input));
    }

    [Fact]
    public void Given_values_map_one_to_one()
    {
        var input = JsonSerializer.Deserialize<PurgeMessagesInput>("""{"olderThanDays":30,"batchSize":250}""", Web)!;

        Assert.Equal(new PurgeMessagesCommand(30, 250), PurgeMessagesJob.ToCommand(input));
    }

    [Theory]
    [InlineData(0, 1000, nameof(PurgeMessagesInput.OlderThanDays))]
    [InlineData(3651, 1000, nameof(PurgeMessagesInput.OlderThanDays))]
    [InlineData(7, 0, nameof(PurgeMessagesInput.BatchSize))]
    [InlineData(7, 10_001, nameof(PurgeMessagesInput.BatchSize))]
    public void The_input_ranges_are_the_command_ranges(int days, int batchSize, string member)
    {
        var input = new PurgeMessagesInput(days, batchSize);
        var results = new List<ValidationResult>();

        // What the dispatcher runs before the job (BB.Jobs JobInput): DataAnnotations on the record's properties.
        var valid = Validator.TryValidateObject(input, new ValidationContext(input), results, validateAllProperties: true);

        Assert.False(valid);
        Assert.Equal(member, Assert.Single(Assert.Single(results).MemberNames));
        Assert.True(PurgeMessagesCommandValidator.Validate(PurgeMessagesJob.ToCommand(input)).IsFailure);
    }

    [Fact]
    public async Task The_job_runs_the_use_case_and_reports_its_progress()
    {
        var purge = new CountingPurge(outbox: 2300, inbox: 40);
        var job = new PurgeMessagesJob(new PurgeMessagesCommandHandler(purge, new FixedClock()), NullLogger<PurgeMessagesJob>.Instance);
        var context = JobContext.Detached(InventoryJobs.PurgeMessagesId);

        await job.ExecuteAsync(new PurgeMessagesInput(OlderThanDays: 14, BatchSize: 1000), context, CancellationToken.None);

        Assert.Equal(["outbox", "outbox", "outbox", "inbox"], purge.Calls);
        Assert.Equal(FixedClock.Now.AddDays(-14), Assert.Single(purge.Cutoffs.Distinct()));
        Assert.Equal(("inbox", 40L), (context.LastProgress!.Step, context.LastProgress.Done));
    }

    [Fact]
    public async Task A_bad_input_that_reaches_the_job_fails_without_a_retry()
    {
        var purge = new CountingPurge(outbox: 10, inbox: 10);
        var job = new PurgeMessagesJob(new PurgeMessagesCommandHandler(purge, new FixedClock()), NullLogger<PurgeMessagesJob>.Instance);

        var error = await Assert.ThrowsAsync<JobInputException>(() =>
            job.ExecuteAsync(new PurgeMessagesInput(OlderThanDays: 0), JobContext.Detached(InventoryJobs.PurgeMessagesId), CancellationToken.None));

        Assert.Contains("OlderThanDays", error.Message, StringComparison.Ordinal);
        Assert.Empty(purge.Calls);
    }

    private sealed class FixedClock : IClock
    {
        public static readonly DateTime Now = new(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc);

        public DateTime UtcNow => Now;
    }

    private sealed class CountingPurge(int outbox, int inbox) : IMessagePurge
    {
        private int _outbox = outbox;
        private int _inbox = inbox;

        public List<string> Calls { get; } = [];

        public List<DateTime> Cutoffs { get; } = [];

        public Task<int> DeleteProcessedOutboxAsync(DateTime processedBeforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            Calls.Add("outbox");
            Cutoffs.Add(processedBeforeUtc);
            var deleted = Math.Min(batchSize, _outbox);
            _outbox -= deleted;
            return Task.FromResult(deleted);
        }

        public Task<int> DeleteHandledInboxAsync(DateTime handledBeforeUtc, int batchSize, CancellationToken cancellationToken)
        {
            Calls.Add("inbox");
            Cutoffs.Add(handledBeforeUtc);
            var deleted = Math.Min(batchSize, _inbox);
            _inbox -= deleted;
            return Task.FromResult(deleted);
        }
    }
}
