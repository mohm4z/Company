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
    private static readonly Guid Refund = Guid.Parse("70000000-0000-0000-0000-000000000008");
    private static readonly Guid Shipment = Guid.Parse("70000000-0000-0000-0000-000000000009");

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
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")),
            new Ledger());

        Assert.True(await dispatcher.DispatchAsync(Created("buying.reserve"), default));
        Assert.True(await dispatcher.DispatchAsync(Created("buying.refund", Refund), default));
        Assert.True(await dispatcher.DispatchAsync(Created("buying.ship", Shipment), default));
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
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")),
            new Ledger());

        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(Created("buying.reserve"), default));
        Assert.Empty(outbox.Sent);
    }

    /// <summary>
    /// The reference for a system that does jobs: its answer is late, the service offers the job again, and the
    /// business work is still done once.
    /// </summary>
    [Fact]
    public async Task A_job_this_system_finished_is_not_done_again_when_the_service_offers_it_again()
    {
        var outbox = new RecordingOutbox();
        var reservations = 0;
        var dispatcher = new WorkflowJobDispatcher(
            [new Handler("buying.reserve", _ =>
            {
                reservations++;
                return WorkflowJobResult.Completed("""{"reserved":1}""");
            })],
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")),
            new Ledger());

        // The answer to attempt 3 does not arrive in time. The service offers the job again: a new event, which the
        // inbox of the consumer has never seen, for the same job.
        Assert.True(await dispatcher.DispatchAsync(Created("buying.reserve", attempt: 3), default));
        Assert.True(await dispatcher.DispatchAsync(Created("buying.reserve", attempt: 4), default));

        Assert.Equal(1, reservations);
        var answers = outbox.Sent.Select(sent => Assert.IsType<CompleteJob>(sent.Message)).Select(answer => (answer.JobId, answer.Attempt, answer.ResultJson));
        Assert.Equal([(JobId, 3, """{"reserved":1}"""), (JobId, 4, """{"reserved":1}""")], answers);
    }

    [Fact]
    public async Task Only_the_last_word_on_a_job_is_kept()
    {
        var outbox = new RecordingOutbox();
        var ledger = new Ledger();
        var calls = new List<string>();
        WorkflowJobResult Called(WorkflowJob job, WorkflowJobResult answer)
        {
            calls.Add(job.JobType + "#" + job.Attempt);
            return answer;
        }

        var dispatcher = new WorkflowJobDispatcher(
            [
                new Handler("buying.reserve", job => Called(job, job.Attempt == 1 ? WorkflowJobResult.Failed("Busy") : WorkflowJobResult.Completed())),
                new Handler("buying.refund", job => Called(job, WorkflowJobResult.Failed("NoBudget", retry: false))),
                new Handler("buying.ship", job => Called(job, WorkflowJobResult.Deferred())),
            ],
            new OutboxWorkflowCommands(outbox, new WorkflowClientIdentity("buying")),
            ledger);

        // A failure the service may offer again is not the last word: the handler is asked again, and then it is done.
        await dispatcher.DispatchAsync(Created("buying.reserve", attempt: 1), default);
        await dispatcher.DispatchAsync(Created("buying.reserve", attempt: 2), default);
        await dispatcher.DispatchAsync(Created("buying.reserve", attempt: 3), default);

        // A failure for good is: it is answered again and not tried again.
        await dispatcher.DispatchAsync(Created("buying.refund", Refund, attempt: 1), default);
        await dispatcher.DispatchAsync(Created("buying.refund", Refund, attempt: 2), default);

        // A deferred job is the handler's own: it is asked again and finds the job in what it wrote down.
        await dispatcher.DispatchAsync(Created("buying.ship", Shipment, attempt: 1), default);
        await dispatcher.DispatchAsync(Created("buying.ship", Shipment, attempt: 2), default);

        Assert.Equal(["buying.reserve#1", "buying.reserve#2", "buying.refund#1", "buying.ship#1", "buying.ship#2"], calls);
        Assert.Equal([JobId, Refund], ledger.Kept.Keys.Order());
        Assert.Equal(
            ["FailJob 1", "CompleteJob 2", "CompleteJob 3", "FailJob 1", "FailJob 2"],
            outbox.Sent.Select(sent => sent.Message switch
            {
                CompleteJob done => "CompleteJob " + done.Attempt,
                FailJob failed => "FailJob " + failed.Attempt,
                _ => "?",
            }));
    }

    [Fact]
    public void Registration_gives_the_host_the_sender_and_the_dispatcher_under_its_code()
    {
        var services = new ServiceCollection().AddWorkflowClient("buying");

        Assert.Equal("buying", Assert.IsType<WorkflowClientIdentity>(Assert.Single(services, service => service.ServiceType == typeof(WorkflowClientIdentity)).ImplementationInstance).Code);
        Assert.Equal(typeof(OutboxWorkflowCommands), Assert.Single(services, service => service.ServiceType == typeof(IWorkflowCommands)).ImplementationType);
        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services, service => service.ServiceType == typeof(WorkflowJobDispatcher)).Lifetime);

        // The ledger of finished jobs lives in the database of the host: the host registers it, the package cannot.
        Assert.DoesNotContain(services, service => service.ServiceType == typeof(IWorkflowJobLedger));
    }

    [Theory]
    [InlineData("B")]
    [InlineData("Buying")]
    [InlineData("7buying")]
    [InlineData("buying desk")]
    public void A_client_code_that_the_service_would_refuse_is_refused_at_registration(string code) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddWorkflowClient(code));

    private static JobCreated Created(string jobType, Guid? jobId = null, int attempt = 3) => new(
        Guid.Parse("c0000000-0000-0000-0000-00000000000c"), Guid.Parse("c0000000-0000-0000-0000-00000000000c"), null, null,
        "buying.order", 1, "PO-7", "buying.order|PO-7", 4, new DateTime(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc),
        jobId ?? JobId, jobType, attempt, """{"sku":"A-1"}""", new DateTime(2026, 12, 13, 5, 5, 0, DateTimeKind.Utc));

    /// <summary>The ledger of a host, in memory: in a system it is a table written in the transaction of the consumer.</summary>
    private sealed class Ledger : IWorkflowJobLedger
    {
        public Dictionary<Guid, WorkflowJobResult> Kept { get; } = [];

        public Task<WorkflowJobResult?> FindAsync(Guid jobId, CancellationToken cancellationToken) => Task.FromResult(Kept.GetValueOrDefault(jobId));

        public void Keep(Guid jobId, WorkflowJobResult outcome) => Kept.Add(jobId, outcome);
    }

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
