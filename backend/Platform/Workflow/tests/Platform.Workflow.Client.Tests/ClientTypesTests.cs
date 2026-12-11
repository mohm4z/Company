using System.Text.Json;
using BB.Application.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Workflow.Contracts;
using Workflow.Contracts.Commands;
using Workflow.Contracts.Events;

namespace Platform.Workflow.Client.Tests;

/// <summary>What a system does with the package: send commands through its outbox, read events, do jobs.</summary>
public class ClientTypesTests
{
    private static readonly Guid JobId = Guid.Parse("70000000-0000-0000-0000-000000000007");

    [Theory]
    [InlineData(4, 5, CaseSeqVerdict.Apply)]
    [InlineData(4, 4, CaseSeqVerdict.Drop)]
    [InlineData(4, 1, CaseSeqVerdict.Drop)]
    [InlineData(4, 7, CaseSeqVerdict.Gap)]
    [InlineData(0, 1, CaseSeqVerdict.Apply)]
    public void The_guard_applies_the_next_event_drops_a_seen_one_and_reports_a_gap(long mark, long caseSeq, CaseSeqVerdict expected) =>
        Assert.Equal(expected, CaseSeqGuard.Check(mark, caseSeq));

    [Fact]
    public void A_record_follows_one_case_and_drops_the_events_of_any_other()
    {
        var old = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        var oldStart = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        // A record that follows no case takes the first one that starts for it.
        Assert.True(CaseSeqGuard.Follows(null, null, old, oldStart));

        // The old case closed at event 9; the business key is used again and the new case counts from 1.
        Assert.True(CaseSeqGuard.Follows(old, oldStart, fresh, oldStart.AddDays(3)));
        Assert.Equal(CaseSeqVerdict.Apply, CaseSeqGuard.Check(fresh, 1, fresh, 2));

        // A late event of the old case never overwrites the new one, and a late start of it is not followed.
        Assert.Equal(CaseSeqVerdict.Drop, CaseSeqGuard.Check(fresh, 2, old, 10));
        Assert.False(CaseSeqGuard.Follows(fresh, oldStart.AddDays(3), old, oldStart));
        Assert.False(CaseSeqGuard.Follows(fresh, oldStart.AddDays(3), fresh, oldStart.AddDays(3)));
    }

    [Fact]
    public void A_command_goes_to_the_outbox_under_the_key_of_its_case_with_the_code_of_the_system()
    {
        var outbox = new RecordingOutbox();
        var commands = new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying"));

        var id = commands.StartCase("buying.order", "PO-7", """{"amount":120}""", actingUserId: JobId);
        commands.CompleteJob("buying.order|PO-7", JobId, 2, """{"ok":true}""");
        commands.UpsertPerson(JobId, "Ali", [new PersonGroup("CLERKS", "*")], []);

        Assert.All(outbox.Sent, sent => Assert.Equal(WorkflowTopics.Commands, sent.Topic));
        var start = Assert.IsType<StartCase>(outbox.Sent[0].Message);
        Assert.Equal((id, "buying", "buying.order|PO-7", "buying.order|PO-7"), (start.CommandId, start.Client, start.CommandKey, outbox.Sent[0].Key));
        var complete = Assert.IsType<CompleteJob>(outbox.Sent[1].Message);
        Assert.Equal((JobId, 2, "buying.order|PO-7"), (complete.JobId, complete.Attempt, outbox.Sent[1].Key));
        Assert.Equal(WorkflowKeys.Person(JobId), outbox.Sent[2].Key);
    }

    [Fact]
    public void An_event_is_read_as_its_record_and_an_unknown_one_is_skipped()
    {
        var created = Created("buying.reserve");
        var payload = JsonSerializer.Serialize(created, WorkflowEventReader.Options);

        Assert.Equal(created, Assert.IsType<JobCreated>(WorkflowEventReader.Read(nameof(JobCreated), payload)));
        Assert.True(WorkflowEventReader.TryRead<JobCreated>(nameof(JobCreated), payload, out var read));
        Assert.Equal(JobId, read.JobId);
        Assert.False(WorkflowEventReader.TryRead<CaseCompleted>(nameof(JobCreated), payload, out _));
        Assert.Null(WorkflowEventReader.Read("SomethingNewer", "{}"));
        Assert.Contains(nameof(CaseVersionChanged), WorkflowEventReader.Known);
        Assert.Contains(nameof(CommandRejected), WorkflowEventReader.Known);
    }

    [Fact]
    public async Task The_dispatcher_runs_the_handler_of_the_job_type_and_sends_its_answer()
    {
        var outbox = new RecordingOutbox();
        var dispatcher = new WorkflowJobDispatcher(
            [
                new Handler("buying.reserve", job => WorkflowJobResult.Completed($$"""{"attempt":{{job.Attempt}}}""")),
                new Handler("buying.refund", _ => WorkflowJobResult.Failed("NoBudget", "The budget is closed.", retry: false)),
                new Handler("buying.ship", _ => WorkflowJobResult.Deferred()),
            ],
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")));

        Assert.True(await dispatcher.DispatchAsync(Created("buying.reserve"), default));
        Assert.True(await dispatcher.DispatchAsync(Created("buying.refund"), default));
        Assert.True(await dispatcher.DispatchAsync(Created("buying.ship"), default));
        Assert.False(await dispatcher.DispatchAsync(Created("stock.count"), default));

        Assert.Equal(2, outbox.Sent.Count);
        var complete = Assert.IsType<CompleteJob>(outbox.Sent[0].Message);
        Assert.Equal((JobId, 3, """{"attempt":3}""", "buying"), (complete.JobId, complete.Attempt, complete.ResultJson, complete.Client));
        var fail = Assert.IsType<FailJob>(outbox.Sent[1].Message);
        Assert.Equal(("NoBudget", false, "buying.order|PO-7"), (fail.ErrorCode, fail.Retry, outbox.Sent[1].Key));
        Assert.Equal(["buying.refund", "buying.reserve", "buying.ship"], dispatcher.JobTypes.Order());
    }

    [Fact]
    public async Task An_exception_of_a_handler_is_left_to_the_consumer_and_nothing_is_sent()
    {
        var outbox = new RecordingOutbox();
        var dispatcher = new WorkflowJobDispatcher(
            [new Handler("buying.reserve", _ => throw new InvalidOperationException("The stock service is away."))],
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(Created("buying.reserve"), default));
        Assert.Empty(outbox.Sent);
    }

    [Fact]
    public void Registration_gives_the_host_the_sender_and_the_dispatcher_under_its_code()
    {
        var services = new ServiceCollection().AddWorkflowClient("buying");

        Assert.Equal("buying", Assert.IsType<WorkflowClientIdentity>(Assert.Single(services, service => service.ServiceType == typeof(WorkflowClientIdentity)).ImplementationInstance).Code);
        Assert.Equal(typeof(OutboxWorkflowCommands), Assert.Single(services, service => service.ServiceType == typeof(IWorkflowCommands)).ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services, service => service.ServiceType == typeof(WorkflowJobDispatcher)).Lifetime);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("Buying")]
    [InlineData("7buying")]
    [InlineData("buying desk")]
    public void A_client_code_that_the_service_would_refuse_is_refused_at_registration(string code) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddWorkflowClient(code));

    private static JobCreated Created(string jobType) => new(
        Guid.Parse("c0000000-0000-0000-0000-00000000000c"), Guid.Parse("c0000000-0000-0000-0000-00000000000c"), null, null,
        "buying.order", 1, "PO-7", "buying.order|PO-7", 4, new DateTime(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc),
        JobId, jobType, 3, """{"sku":"A-1"}""", new DateTime(2026, 12, 13, 5, 5, 0, DateTimeKind.Utc));

    private sealed class Handler(string jobType, Func<WorkflowJob, WorkflowJobResult> answer) : IWorkflowJobHandler
    {
        public string JobType => jobType;

        public Task<WorkflowJobResult> HandleAsync(WorkflowJob job, CancellationToken cancellationToken) => Task.FromResult(answer(job));
    }

    private sealed class RecordingOutbox : IOutbox
    {
        public List<(string Topic, string Key, object Message)> Sent { get; } = [];

        public void Enqueue<TEvent>(string topic, string key, TEvent integrationEvent)
            where TEvent : class =>
            Sent.Add((topic, key, integrationEvent));
    }
}
