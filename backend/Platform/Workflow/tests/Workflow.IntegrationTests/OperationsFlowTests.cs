using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Domain.Engine;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Workers that take jobs with a lease, jobs that are tried again, a case that is suspended and resumed, an
/// operator's move, and incidents: through the real host over a real database with a clock the test moves.
/// </summary>
public sealed class OperationsFlowTests : IAsyncLifetime
{
    private const string Receipt = """{"paid":true}""";
    /// <summary>Two branches wait for the same message; branch A reads a number from it that the message may not hold.</summary>
    private const string Pair = """
        {
          "schemaVersion": 1,
          "key": "buying.pair",
          "owner": "buying",
          "name": { "en": "Pair", "ar": "زوج" },
          "messages": [ { "name": "go", "payload": { "level": { "type": "string" } }, "whenNotAwaited": "keep", "keepFor": "P1D" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "BOTH", "kind": "fork", "name": { "en": "Both", "ar": "كلاهما" },
              "branches": [ { "code": "A", "start": "A_WAIT" }, { "code": "B", "start": "B_WAIT" } ], "join": "all" },
            { "code": "A_WAIT", "kind": "wait", "name": { "en": "A waits", "ar": "أ ينتظر" } },
            { "code": "A_END", "kind": "end", "name": { "en": "A ends", "ar": "نهاية أ" }, "outcome": "DONE" },
            { "code": "B_WAIT", "kind": "wait", "name": { "en": "B waits", "ar": "ب ينتظر" } },
            { "code": "B_END", "kind": "end", "name": { "en": "B ends", "ar": "نهاية ب" }, "outcome": "DONE" },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "BOTH", "trigger": "automatic", "order": 1 },
            { "code": "A_GO", "from": "A_WAIT", "to": "A_END", "trigger": "message", "order": 1, "message": "go",
              "effects": [ { "do": "setPriority", "value": { "$": "message.level" } } ] },
            { "code": "B_GO", "from": "B_WAIT", "to": "B_END", "trigger": "message", "order": 1, "message": "go" },
            { "code": "JOINED", "from": "BOTH", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = "kafka.invalid:9092",
            ["Authentication:Authority"] = "https://identity.invalid/",
        });
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var clerk = new PersonRecord("buying", Clerk, null, [("CLERKS", "*")], []);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(clerk, default))).IsSuccess);
        foreach (var document in new[] { SampleDocuments.Settlement, Pair, SampleDocuments.Signing, Scoped, SampleDocuments.Leave, SampleDocuments.DualControl, SampleDocuments.Gate })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Workers_take_a_job_with_a_lease_and_the_next_attempt_after_a_failure()
    {
        var id = await ToPay("ST-1");

        var first = Assert.Single((await Activate("worker-a", 120)).Jobs);
        Assert.Equal(("Leased", 1, "buying.pay", id), (first.Status, first.Attempt, first.JobType, first.CaseId));
        Assert.NotNull(first.LeaseToken);

        // While the lease holds no other worker gets the job; only its holder may keep it longer.
        Assert.Empty((await Activate("worker-b", 120)).Jobs);
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await In(services => services.GetRequiredService<JobService>().ExtendAsync(first.Id, Guid.NewGuid(), 60, default))).Errors));
        Assert.True((await In(services => services.GetRequiredService<JobService>().ExtendAsync(first.Id, first.LeaseToken!.Value, 120, default))).IsSuccess);

        // The first worker died: its lease runs out and another worker takes the same attempt.
        _clock.Advance(TimeSpan.FromMinutes(3));
        var second = Assert.Single((await Activate("worker-b", 120)).Jobs);
        Assert.Equal(1, second.Attempt);
        Assert.NotEqual(first.LeaseToken, second.LeaseToken);
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await Fail(first.Id, new JobFailure("LATE", null, true, 1, first.LeaseToken))).Errors));

        // It fails and asks for another attempt: nothing is offered until the wait is over.
        Assert.True((await Fail(second.Id, new JobFailure("BANK_DOWN", "no answer", true, 1, second.LeaseToken))).IsSuccess);
        Assert.Empty((await Activate("worker-b", 120)).Jobs);
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await Rounds().FireDueTimersAsync(default));

        var third = Assert.Single((await Activate("worker-b", 120)).Jobs);
        Assert.Equal(2, third.Attempt);
        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(third.Id, Receipt, third.LeaseToken, null, default))).IsSuccess);

        var done = await Case(id);
        Assert.Equal(("Completed", "PAID"), (done.Status, done.Outcome));
        Assert.Equal(2, (await Events()).Count(name => name == "workflow.jobs.v1:JobCreated"));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));
    }

    [Fact]
    public async Task A_suspended_case_waits_and_goes_on_from_the_same_point()
    {
        var id = await Start("ST-2");
        var taskId = Assert.Single((await Case(id)).Tasks).Id;

        var held = await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "audit", Requester, null, default));
        Assert.True(held.IsSuccess, string.Join("; ", held.Errors));
        Assert.Equal(("Suspended", "Suspended"), (held.Value.Status, Assert.Single(held.Value.Tasks).Status));
        Assert.Empty(held.Value.Timers);

        // Nobody works it and its deadline does not pass, however long it stays suspended.
        Assert.Equal(WorkflowErrors.Case.Suspended, Assert.Single((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(taskId, Clerk, default))).Errors));
        Assert.Empty(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, Clerk, 50, default)));
        _clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(0, await Rounds().FireDueTimersAsync(default));

        var back = await In(services => services.GetRequiredService<CaseService>().ResumeAsync(id, "audit over", Requester, null, default));
        Assert.True(back.IsSuccess, string.Join("; ", back.Errors));
        Assert.Equal("Running", back.Value.Status);
        Assert.Equal(_clock.GetUtcNow().UtcDateTime.AddDays(1), Assert.Single(back.Value.Tasks).DueAtUtc);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(taskId, Clerk, default))).IsSuccess);

        // A result that comes while the case is suspended waits, and is applied when the case runs again.
        Assert.True((await In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Clerk, new ActionInput("OK", null, null, null), default))).IsSuccess);
        var jobId = await JobId(id);
        Assert.True((await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "second audit", Requester, null, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, Receipt, null, default))).IsSuccess);
        Assert.Equal(("Suspended", "PAY"), ((await Case(id)).Status, (await Case(id)).Step));

        var done = await In(services => services.GetRequiredService<CaseService>().ResumeAsync(id, null, Requester, null, default));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal(("Completed", "PAID"), (done.Value.Status, done.Value.Outcome));

        var events = await Events();
        Assert.Equal(2, events.Count(name => name == "workflow.cases.v1:CaseSuspended"));
        Assert.Equal(2, events.Count(name => name == "workflow.cases.v1:CaseResumed"));
        Assert.Equal("workflow.cases.v1:CaseCompleted", events[^1]);
    }

    [Fact]
    public async Task An_operator_moves_a_case_to_another_step_of_its_flow()
    {
        var id = await Start("ST-3");

        var refused = await In(services => services.GetRequiredService<CaseService>().MoveAsync(id, "NOWHERE", "repair", Requester, null, default));
        Assert.Equal(WorkflowErrors.Action.NotOffered.Code, Assert.Single(refused.Errors).Code);

        var moved = await In(services => services.GetRequiredService<CaseService>().MoveAsync(id, "PAY", "the clerk is away", Requester, null, default));
        Assert.True(moved.IsSuccess, string.Join("; ", moved.Errors));
        Assert.Equal("PAY", moved.Value.Step);
        Assert.Empty(moved.Value.Tasks);
        Assert.Single((await Activate("worker-a", 60)).Jobs);

        var history = await In(services => services.GetRequiredService<CaseService>().HistoryAsync(id, Requester, default));
        Assert.Contains(history.Value, line => line.Kind == "OperatorMoved" && line.Comment == "the clerk is away");
    }

    [Fact]
    public async Task A_job_out_of_retries_is_an_incident_an_operator_sees_and_resolves()
    {
        var id = await ToPay("ST-4");
        var jobId = await JobId(id);

        Assert.True((await Fail(jobId, new JobFailure("BROKEN", "bad account"))).IsSuccess);

        var incident = Assert.Single(await Incidents(all: false));
        Assert.Equal(("JobRetriesExhausted", id, jobId, "Open", "PAY"), (incident.Kind, incident.CaseId, incident.RefId, incident.Status, incident.Step));
        Assert.Equal(incident.Id, Assert.Single((await Case(id)).Incidents).Id);
        Assert.Empty((await Activate("worker-a", 60)).Jobs);

        // The operator had the account fixed: the job is offered again.
        Assert.True((await In(services => services.GetRequiredService<OperationsService>().ResolveIncidentAsync(incident.Id, Requester, default))).IsSuccess);
        Assert.Empty(await Incidents(all: false));
        var closed = Assert.Single(await Incidents(all: true));
        Assert.Equal(("Resolved", "Resolved", Requester), (closed.Status, closed.Resolution, closed.ResolvedBy));
        Assert.Equal(2, Assert.Single((await Activate("worker-a", 60)).Jobs).Attempt);
        Assert.Equal(
            WorkflowErrors.Incident.NotFound,
            Assert.Single((await In(services => services.GetRequiredService<OperationsService>().ResolveIncidentAsync(incident.Id, Requester, default))).Errors));

        var events = await Events();
        Assert.Contains("workflow.cases.v1:CaseIncidentRaised", events);
        Assert.Contains("workflow.cases.v1:CaseIncidentResolved", events);
    }

    [Fact]
    public async Task A_job_outcome_the_case_cannot_take_is_kept_beside_one_incident_and_a_repair_tries_it_again()
    {
        var id = await ToPay("ST-5");
        var jobId = await JobId(id);

        // The result is not the receipt the definition declares. The worker did its work: it is heard, both times.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var heard = await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, "5", null, default));
            Assert.True(heard.IsSuccess, string.Join("; ", heard.Errors));
        }

        var stuck = await Case(id);
        Assert.Equal(("Running", "PAY"), (stuck.Status, stuck.Step));
        var incident = Assert.Single(stuck.Incidents);
        Assert.Equal(("MoveFailed", "ValueInvalid", 2), (incident.Kind, incident.Cause, incident.Occurrences));
        var waiting = await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.AsNoTracking().SingleAsync(job => job.Id == jobId));
        Assert.Equal((WorkJob.ParkedCompleted, "5", true), (waiting.Parked, waiting.Result, waiting.IsOpen));

        // The operator says it is repaired while the cause is still there: the outcome is tried again, and the incident stays.
        var still = await In(services => services.GetRequiredService<OperationsService>().ResolveIncidentAsync(incident.Id, Requester, default));
        Assert.Equal(WorkflowErrors.Action.DataError.Code, Assert.Single(still.Errors).Code);
        var open = Assert.Single(await Incidents(all: false));
        Assert.Equal((incident.Id, 3), (open.Id, open.Occurrences));

        // The right result replaces the one that waits, and leaving the step closes the incident.
        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, Receipt, null, default))).IsSuccess);
        Assert.Equal("PAID", (await Case(id)).Outcome);
        Assert.Equal("StepLeft", Assert.Single(await Incidents(all: true)).Resolution);
    }

    [Fact]
    public void The_operator_and_worker_endpoints_are_mapped()
    {
        var routes = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText?.TrimEnd('/')).ToList();
        string[] expected =
        [
            "/v1/cases/{id:guid}/suspend", "/v1/cases/{id:guid}/resume", "/v1/cases/{id:guid}/move",
            "/v1/incidents", "/v1/incidents/{id:guid}/resolve", "/v1/jobs/activate", "/v1/jobs/{id:guid}/extend",
        ];
        Assert.All(expected, route => Assert.Contains(route, routes));
    }

    [Fact]
    public async Task What_waited_for_one_case_cannot_undo_the_resume_of_the_others()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.pair", "PR-1", null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        Assert.True((await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "audit", Requester, null, default))).IsSuccess);

        // The message is accepted for both branches. Branch A will not be able to take it: its level is no number.
        var delivered = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "go", null, "buying.pair", "PR-1", null, "{\"level\":\"high\"}", null, null), default));
        Assert.True(delivered.IsSuccess, string.Join("; ", delivered.Errors));
        Assert.Equal("Kept", delivered.Value.Outcome);

        // A month passes, far beyond the day the definition keeps a message nobody awaited: the parked rows stay.
        _clock.Advance(TimeSpan.FromDays(30));
        await Rounds().OfferKeptMessagesAsync(default);
        var parked = await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.AsNoTracking().ToListAsync());
        Assert.Equal(2, parked.Count);
        Assert.All(parked, row => Assert.True(row.IsParked && row.ExpiresAt is null));

        // The resume is saved, and each case goes on by itself.
        var resumed = await In(services => services.GetRequiredService<CaseService>().ResumeAsync(id, "audit over", Requester, null, default));
        Assert.True(resumed.IsSuccess, string.Join("; ", resumed.Errors));
        Assert.Equal(("Running", "BOTH"), (resumed.Value.Status, resumed.Value.Step));

        var branches = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == id).ToDictionaryAsync(@case => @case.BranchCode!));
        Assert.Equal((CaseStatus.Completed, "B_END"), (branches["B"].Status, branches["B"].Step));
        Assert.Equal((CaseStatus.Running, "A_WAIT"), (branches["A"].Status, branches["A"].Step));

        // Branch A keeps its message, the timer that will try again, and an incident that says why it stands.
        var left = await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.AsNoTracking().SingleAsync());
        Assert.Equal(branches["A"].Id, left.ParkedFor);
        Assert.True(await In(services => services.GetRequiredService<WorkflowDbContext>().Timers.AsNoTracking()
            .AnyAsync(timer => timer.CaseId == left.ParkedFor && timer.Kind == TimerKind.Continue && timer.Status == TimerStatus.Pending)));
        var incident = await In(services => services.GetRequiredService<WorkflowDbContext>().Incidents.AsNoTracking().SingleAsync());
        Assert.Equal((IncidentKind.MoveFailed, branches["A"].Id, IncidentStatus.Open), (incident.Kind, incident.CaseId, incident.Status));
    }

    [Fact]
    public async Task A_job_a_worker_took_is_reported_with_its_lease_and_a_suspended_case_gives_out_none()
    {
        var id = await ToPay("ST-7");
        var jobId = await JobId(id);

        // While the case is suspended its job is not given out.
        Assert.True((await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "audit", Requester, null, default))).IsSuccess);
        Assert.Empty((await Activate("worker-a", 120)).Jobs);
        Assert.True((await In(services => services.GetRequiredService<CaseService>().ResumeAsync(id, null, Requester, null, default))).IsSuccess);
        var mine = Assert.Single((await Activate("worker-a", 120)).Jobs);
        Assert.Equal((jobId, "Leased"), (mine.Id, mine.Status));

        // Over the pull API nobody reports a taken job without its token.
        var jobs = (Func<IServiceProvider, JobService>)(services => services.GetRequiredService<JobService>());
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await In(services => jobs(services).CompleteAsync(jobId, Receipt, (Guid?)null, null, default))).Errors));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await Fail(jobId, new JobFailure("BANK_DOWN", null, true, 1))).Errors));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await In(services => jobs(services).CompleteAsync(jobId, Receipt, Guid.NewGuid(), null, default))).Errors));

        // The lease runs out. It cannot be brought back, and a failure of the worker that lost it is not heard:
        // the attempt is free for another worker.
        _clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await In(services => jobs(services).ExtendAsync(jobId, mine.LeaseToken!.Value, 120, default))).Errors));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single((await Fail(jobId, new JobFailure("BANK_DOWN", null, true, 1, mine.LeaseToken))).Errors));
        Assert.Equal(("Running", "PAY"), ((await Case(id)).Status, (await Case(id)).Step));

        // Its result is: nobody else took the job, and work done is work done.
        Assert.True((await In(services => jobs(services).CompleteAsync(jobId, Receipt, mine.LeaseToken, null, default))).IsSuccess);
        Assert.Equal("PAID", (await Case(id)).Outcome);
    }

    [Fact]
    public async Task The_client_system_reports_a_job_over_Kafka_whoever_took_it()
    {
        var id = await ToPay("ST-8");
        var jobId = await JobId(id);
        Assert.Single((await Activate("worker-a", 120)).Jobs);

        Assert.True((await In(services => services.GetRequiredService<JobService>().CompleteAsync(jobId, Receipt, "buying", default))).IsSuccess);
        Assert.Equal("PAID", (await Case(id)).Outcome);
    }

    [Fact]
    public async Task A_message_one_case_cannot_take_is_kept_for_it_while_the_others_take_it()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.pair", "PR-2", null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;

        // Both branches wait for it and the tree runs. Branch A cannot take it: its level is no number.
        var message = new MessageInput(Guid.NewGuid(), "go", null, "buying.pair", "PR-2", null, "{\"level\":\"high\"}", null, null);
        var delivered = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(message, default));
        Assert.True(delivered.IsSuccess, string.Join("; ", delivered.Errors));
        Assert.Equal("Kept", delivered.Value.Outcome);

        var branches = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == id).ToDictionaryAsync(@case => @case.BranchCode!));
        Assert.Equal((CaseStatus.Completed, "B_END"), (branches["B"].Status, branches["B"].Step));
        Assert.Equal((CaseStatus.Running, "A_WAIT"), (branches["A"].Status, branches["A"].Step));

        // The message waits for branch A alone, and the incident is on branch A alone.
        var parked = await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.AsNoTracking().SingleAsync());
        Assert.Equal((branches["A"].Id, message.MessageId, (DateTime?)null), (parked.ParkedFor, parked.MessageId, parked.ExpiresAt));
        var incident = Assert.Single(await Incidents(all: true));
        Assert.Equal(("MoveFailed", branches["A"].Id, "Open"), (incident.Kind, incident.CaseId, incident.Status));

        // The sender delivers it again: it was accepted once, and nothing is applied or kept twice.
        var again = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(message, default));
        Assert.Equal(DeliveryDto.Duplicate, again.Value.Outcome);
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));

        // "Repaired" while the message still cannot be taken: the incident stays open.
        var still = await In(services => services.GetRequiredService<OperationsService>().ResolveIncidentAsync(incident.Id, Requester, default));
        Assert.Equal(WorkflowErrors.Action.DataError.Code, Assert.Single(still.Errors).Code);

        // The operator closes the branch by hand: the tree ends and keeps nothing.
        var moved = await In(services => services.GetRequiredService<CaseService>().MoveAsync(branches["A"].Id, "A_END", "closed by hand", Requester, null, default));
        Assert.True(moved.IsSuccess, string.Join("; ", moved.Errors));
        Assert.Equal(("Completed", "DONE"), ((await Case(id)).Status, (await Case(id)).Step));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync()));
        Assert.Empty(await Incidents(all: false));
    }

    [Fact]
    public async Task A_request_repeated_with_its_key_changes_nothing_whatever_became_of_the_first_answer()
    {
        // A start without a business key: only the receipt tells a repeat from a new request.
        var input = new StartCaseInput("buying.settlement", null, null, null, null, Requester, null);
        var first = await With("http:start-1", services => services.GetRequiredService<CaseService>().StartAsync(input, default));
        var again = await With("http:start-1", services => services.GetRequiredService<CaseService>().StartAsync(input, default));
        Assert.True(first.Value.Created);
        Assert.Equal((first.Value.Case.Id, false), (again.Value.Case.Id, again.Value.Created));
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
        var receipt = await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.AsNoTracking().SingleAsync());
        Assert.Equal(("http:start-1", first.Value.Case.Id), (receipt.RequestKey, receipt.CaseId));

        // Another key is another request.
        var other = await With("http:start-2", services => services.GetRequiredService<CaseService>().StartAsync(input, default));
        Assert.NotEqual(first.Value.Case.Id, other.Value.Case.Id);

        // A refused action leaves no receipt: the same request, sent again, is judged again.
        var id = first.Value.Case.Id;
        var taskId = Assert.Single((await Case(id)).Tasks).Id;
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(taskId, Clerk, default))).IsSuccess);
        Task<BB.Domain.Result<TaskDto>> Act(string? key, string action) => key is null
            ? In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Clerk, new ActionInput(action, null, null, null), default))
            : With(key, services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Clerk, new ActionInput(action, null, null, null), default));
        Assert.True((await Act("http:act-1", "NOT_OFFERED")).IsFailure);
        Assert.False(await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.AnyAsync(known => known.RequestKey == "http:act-1")));

        // The action is applied once. Its repeat is answered with the case as it stands, one step on, and applies nothing.
        Assert.True((await Act("http:act-1", "OK")).IsSuccess);
        var repeat = await Act("http:act-1", "OK");
        Assert.True(repeat.IsSuccess, string.Join("; ", repeat.Errors));
        Assert.Equal(("Completed", "PAY"), (repeat.Value.Status, (await Case(id)).Step));
        Assert.Single(await In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Where(job => job.CaseId == id).ToListAsync()));

        // The same call with no key is a new request: the task is done, so it is refused.
        Assert.True((await Act(null, "OK")).IsFailure);
    }

    [Fact]
    public async Task A_request_that_saves_more_than_once_is_not_a_repeat_of_itself()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.pair", "PR-3", null, null, null, Requester, null), default));
        var id = started.Value.Case.Id;
        Assert.True((await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "audit", Requester, null, default))).IsSuccess);
        Assert.True((await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "go", null, "buying.pair", "PR-3", null, "{\"level\":\"high\"}", null, null), default))).IsSuccess);

        // The resume saves, then each case goes on in a command of its own: those commands belong to the same request.
        var resumed = await With("http:resume-1", services => services.GetRequiredService<CaseService>().ResumeAsync(id, null, Requester, null, default));
        Assert.True(resumed.IsSuccess, string.Join("; ", resumed.Errors));
        var branch = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking().SingleAsync(@case => @case.ParentCaseId == id && @case.BranchCode == "B"));
        Assert.Equal(CaseStatus.Completed, branch.Status);
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync(known => known.RequestKey == "http:resume-1")));

        // Its repeat is no error, though the case is no longer suspended.
        var again = await With("http:resume-1", services => services.GetRequiredService<CaseService>().ResumeAsync(id, null, Requester, null, default));
        Assert.True(again.IsSuccess, string.Join("; ", again.Errors));
        Assert.Equal("Running", again.Value.Status);
    }

    /// <summary>A settlement whose clerks, and whose readers, are the ones of the unit of the case.</summary>
    private static readonly string Scoped = SampleDocuments.Settlement
        .Replace("\"key\": \"buying.settlement\",", "\"key\": \"buying.scoped\", \"access\": { \"read\": { \"groups\": [\"CLERKS\"], \"scoped\": true } },", StringComparison.Ordinal)
        .Replace("\"actors\": { \"groups\": [\"CLERKS\"] }", "\"actors\": { \"groups\": [\"CLERKS\"], \"scoped\": true }", StringComparison.Ordinal);

    [Fact]
    public async Task A_scoped_group_means_its_members_of_the_unit_of_the_case_on_every_path()
    {
        var north = Guid.Parse("a1111111-1111-1111-1111-111111111111");
        var south = Guid.Parse("a2222222-2222-2222-2222-222222222222");
        foreach (var (person, unit) in new[] { (north, "NORTH"), (south, "SOUTH") })
        {
            var record = new PersonRecord("buying", person, null, [("CLERKS", unit)], []);
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }

        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.scoped", null, "NORTH", null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        var taskId = await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks.Where(task => task.CaseId == id).Select(task => task.Id).SingleAsync());

        // The task list: the clerk of the north and the clerk of every unit (the fixture's), not the clerk of the south.
        async Task<bool> Offered(Guid person) =>
            (await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, person, 50, default))).Any(task => task.Id == taskId);
        Assert.Equal((true, false, true), (await Offered(north), await Offered(south), await Offered(Clerk)));

        // The case, alone and in the list.
        async Task<bool> Reads(Guid person) =>
            (await In(services => services.GetRequiredService<CaseService>().GetAsync(id, person, default))).IsSuccess;
        async Task<bool> Lists(Guid person) =>
            (await In(services => services.GetRequiredService<CaseService>().ListAsync(person, false, 50, default))).Any(found => found.Id == id);
        Assert.Equal((true, false, true), (await Reads(north), await Reads(south), await Reads(Clerk)));
        Assert.Equal((true, false, true), (await Lists(north), await Lists(south), await Lists(Clerk)));

        // Taking the task.
        Task<BB.Domain.Result<TaskDto>> Claim(Guid person) => In(services => services.GetRequiredService<TaskService>().ClaimAsync(taskId, person, default));
        Assert.True((await Claim(south)).IsFailure);
        Assert.True((await Claim(north)).IsSuccess);
    }

    [Fact]
    public async Task The_pending_pass_offers_a_kept_message_whose_time_has_come()
    {
        // The gate opens in an hour. The message comes now: its condition does not hold, and the case keeps it.
        var opens = _clock.GetUtcNow().UtcDateTime.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.gate", "GT-1", null, null, "{\"openAt\":\"" + opens + "\"}", Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        var delivered = await In(services => services.GetRequiredService<MessageService>().DeliverAsync(
            new MessageInput(Guid.NewGuid(), "go", null, "buying.gate", "GT-1", null, "{\"level\":\"high\"}", null, null), default));
        Assert.True(delivered.IsSuccess, string.Join("; ", delivered.Errors));
        Assert.Equal("Kept", delivered.Value.Outcome);

        // Too early: the pass offers it, nobody takes it, and nothing of the case is written.
        var before = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking().SingleAsync(row => row.Id == id));
        Assert.Equal(0, await Rounds().OfferKeptMessagesAsync(default));
        var after = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking().SingleAsync(row => row.Id == id));
        Assert.Equal(("WAIT", before.Version), (after.Step, after.Version));

        // The hour passes and nothing moves the case: no step is entered, so only the pass can offer the message.
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await Rounds().OfferKeptMessagesAsync(default));
        var done = await Case(id);
        Assert.Equal(("Completed", "DONE"), (done.Status, done.Step));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().KeptMessages.CountAsync(row => row.CaseId == id)));
    }

    [Fact]
    public async Task Who_acted_in_a_branch_that_is_finished_still_counts_for_the_whole_tree()
    {
        var first = Guid.Parse("c2222222-2222-2222-2222-222222222222");
        var second = Guid.Parse("c3333333-3333-3333-3333-333333333333");
        foreach (var person in new[] { first, second })
        {
            var record = new PersonRecord("buying", person, null, [("CLERKS", "*")], []);
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }

        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.dual", null, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        Task<Guid> TaskAt(string step) => In(services => services.GetRequiredService<WorkflowDbContext>().Tasks
            .Where(task => task.Step == step && services.GetRequiredService<WorkflowDbContext>().Cases.Any(member => member.Id == task.CaseId && member.RootCaseId == id))
            .Select(task => task.Id).SingleAsync());
        Task<BB.Domain.Result<TaskDto>> Claim(Guid task, Guid person) => In(services => services.GetRequiredService<TaskService>().ClaimAsync(task, person, default));
        Task<BB.Domain.Result<TaskDto>> Do(Guid task, Guid person, string action) =>
            In(services => services.GetRequiredService<TaskService>().CompleteAsync(task, person, new ActionInput(action, null, null, null), default));

        // Each check is made in a branch of its own; both branches are finished and the tree goes on in the root.
        foreach (var (step, person, action) in new[] { ("A_CHECK", first, "A_OK"), ("B_CHECK", second, "B_OK") })
        {
            var check = await TaskAt(step);
            Assert.True((await Claim(check, person)).IsSuccess);
            Assert.True((await Do(check, person, action)).IsSuccess);
        }

        Assert.Equal("APPROVE", (await Case(id)).Step);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync(member => member.RootCaseId == id && member.ParentCaseId != null && member.Status == CaseStatus.Running)));

        // Neither of the two who checked may sign, though the branches they worked in are closed. A third clerk may.
        var sign = await TaskAt("APPROVE");
        Assert.True((await Claim(sign, first)).IsFailure);
        Assert.True((await Claim(sign, second)).IsFailure);
        Assert.True((await Claim(sign, Clerk)).IsSuccess);
        Assert.True((await Do(sign, Clerk, "SIGN")).IsSuccess);

        // The filing goes back to the person who made the first check, in a branch that is long closed.
        var file = await TaskAt("FILE");
        var held = await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().SingleAsync(task => task.Id == file));
        Assert.Equal((WorkTaskStatus.Reserved, first), (held.Status, held.Assignee));
    }

    [Fact]
    public async Task A_task_goes_to_the_manager_of_a_person_the_form_names()
    {
        var employee = Guid.Parse("e1111111-1111-1111-1111-111111111111");
        var boss = Guid.Parse("b1111111-1111-1111-1111-111111111111");
        var record = new PersonRecord("buying", employee, null, [], [("line", boss)]);
        Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);

        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.leave", null, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        var id = started.Value.Case.Id;
        var fill = Assert.Single(started.Value.Case.Tasks).Id;

        // The employee is named in the same command that opens the manager's task: nobody could load their links before.
        var sent = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(
            fill, Requester, new ActionInput("SEND", "{\"employee\":\"" + employee.ToString("D") + "\"}", null, null), default));
        Assert.True(sent.IsSuccess, string.Join("; ", sent.Errors));
        var ask = await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().SingleAsync(task => task.CaseId == id && task.Step == "ASK"));
        var candidate = Assert.Single(ask.Candidates);
        Assert.Equal((CandidateKind.User, boss.ToString("D")), (candidate.Kind, candidate.Value));

        // Read later, the manager is still a candidate and the requester is not.
        Assert.Contains(await In(services => services.GetRequiredService<TaskService>().ListAsync(TaskView.Available, boss, 50, default)), task => task.Id == ask.Id);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(ask.Id, boss, default))).IsSuccess);
    }

    [Fact]
    public async Task A_case_action_names_the_step_visit_it_was_offered_at()
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.signing", null, null, null, null, Requester, null), default));
        var id = started.Value.Case.Id;
        var seen = started.Value.Case.StepVisit;
        Assert.Equal(("FIRST", "APPROVE"), (started.Value.Case.Step, Assert.Single(started.Value.Case.Actions).Code));
        Task<BB.Domain.Result<CaseDto>> Approve(int? visit) => In(services => services.GetRequiredService<CaseService>().ActAsync(
            id, Requester, new ActionInput("APPROVE", null, null, null, visit), default));

        // Without the visit the request is not judged at all.
        Assert.Equal(WorkflowErrors.Action.StepVisitRequired, Assert.Single((await Approve(null)).Errors));

        var first = await Approve(seen);
        Assert.True(first.IsSuccess, string.Join("; ", first.Errors));
        Assert.Equal("SECOND", first.Value.Step);
        Assert.True(first.Value.StepVisit > seen);

        // The same approval from the screen of the first step does not approve the second.
        Assert.Equal(WorkflowErrors.Action.StepMoved, Assert.Single((await Approve(seen)).Errors));
        Assert.Equal("SECOND", (await Case(id)).Step);

        var second = await Approve(first.Value.StepVisit);
        Assert.Equal(("DONE", "Completed"), (second.Value.Step, second.Value.Status));
    }

    /// <summary>Serves a call as an HTTP request that carries an Idempotency-Key.</summary>
    private Task<T> With<T>(string receipt, Func<IServiceProvider, Task<T>> body) =>
        In(services =>
        {
            services.GetRequiredService<RequestReceipt>().Use(receipt);
            return body(services);
        });

    private WorkerRounds Rounds() => _app.Services.GetRequiredService<WorkerRounds>();

    private async Task<Guid> Start(string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.settlement", businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value.Case.Id;
    }

    /// <summary>A settlement the clerk has checked: it waits for the payment job.</summary>
    private async Task<Guid> ToPay(string businessKey)
    {
        var id = await Start(businessKey);
        var taskId = Assert.Single((await Case(id)).Tasks).Id;
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(taskId, Clerk, default))).IsSuccess);
        var done = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(taskId, Clerk, new ActionInput("OK", null, null, null), default));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        Assert.Equal("PAY", (await Case(id)).Step);
        return id;
    }

    private async Task<CaseDto> Case(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Requester, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private Task<Guid> JobId(Guid caseId) =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Jobs.Where(job => job.CaseId == caseId).Select(job => job.Id).SingleAsync());

    private async Task<JobBatchDto> Activate(string worker, int leaseSeconds)
    {
        var taken = await In(services => services.GetRequiredService<JobService>().ActivateAsync(["buying.pay"], 5, leaseSeconds, worker, default));
        Assert.True(taken.IsSuccess, string.Join("; ", taken.Errors));
        return taken.Value;
    }

    private Task<BB.Domain.Result> Fail(Guid jobId, JobFailure failure) =>
        In(services => services.GetRequiredService<JobService>().FailAsync(jobId, failure, null, pull: true, default));

    private Task<IReadOnlyList<IncidentDto>> Incidents(bool all) =>
        In(services => services.GetRequiredService<OperationsService>().IncidentsAsync(null, all, null, default));

    private Task<List<string>> Events() =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .OrderBy(message => message.Id).Select(message => message.Topic + ":" + message.EventType).ToListAsync());

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
