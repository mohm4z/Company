using BB.Messaging.Outbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

public sealed class WorkflowOracleFactAttribute : FactAttribute
{
    public const string Connection = "WORKFLOW_ORACLE_TEST_CONNECTION";

    public WorkflowOracleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Connection)))
        {
            Skip = $"An isolated Workflow schema is required ({Connection}).";
        }
    }
}

public sealed class OracleRecoveryTests
{
    [WorkflowOracleFact]
    public async Task An_actor_recorded_on_a_closed_legacy_branch_cannot_approve_again()
    {
        var starter = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var accountant = Guid.NewGuid();
        var key = "buying.p" + Guid.NewGuid().ToString("N")[..12];
        await using var app = Build(new ManualTime(DateTimeOffset.UtcNow));
        await MigrateAsync(app);
        Task<T> In<T>(Func<IServiceProvider, Task<T>> operation) => RequestAsync(app, operation);
        foreach (var subject in new[] { manager, accountant })
        {
            var record = new PersonRecord("buying", subject, null, [("MANAGERS", "*"), ("FINANCE", "*")], []);
            Assert.True((await In(sp => sp.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }
        var imported = await In(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(
            SampleDocuments.Purchase.Replace("buying.purchase", key, StringComparison.Ordinal), null, starter, default));
        Assert.True(imported.IsSuccess);
        Assert.True((await In(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, starter, default))).IsSuccess);
        var root = (await In(sp => sp.GetRequiredService<CaseService>().StartAsync(
            new(key, "ROOT", null, null, """{"amount":1}""", starter, null), default))).Value.Case;
        var branch = (await In(sp => sp.GetRequiredService<CaseService>().StartAsync(
            new(key, "BRANCH", null, null, """{"amount":5000}""", starter, null), default))).Value.Case;
        Assert.True((await In(sp => sp.GetRequiredService<TaskService>().CompleteAsync(
            Assert.Single(branch.Tasks).Id, manager, new("APPROVE", null, null, null), default))).IsSuccess);
        Assert.True((await In(sp => sp.GetRequiredService<CaseService>().CancelAsync(branch.Id, "finished branch", starter, null, default))).IsSuccess);
        // Old writers stored STEP_ACTORS on the closed child. Recreate that persisted layout without touching its ledger.
        await In(sp => sp.GetRequiredService<WorkflowDbContext>().Cases.Where(c => c.Id == branch.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ParentCaseId, root.Id).SetProperty(c => c.RootCaseId, root.Id).SetProperty(c => c.Depth, 1)));
        var taskId = Assert.Single(root.Tasks).Id;
        var refused = await In(sp => sp.GetRequiredService<TaskService>().ClaimAsync(taskId, manager, default));
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(refused.Errors));
        Assert.True((await In(sp => sp.GetRequiredService<TaskService>().ClaimAsync(taskId, accountant, default))).IsSuccess);
    }

    [WorkflowOracleFact]
    public async Task Queue_counts_follow_the_case_scope_and_the_workers_membership()
    {
        var person = Guid.NewGuid();
        var key = "buying.q" + Guid.NewGuid().ToString("N")[..12];
        await using var app = Build(new ManualTime(DateTimeOffset.UtcNow));
        await MigrateAsync(app);
        Task<T> In<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(app, command);
        var directory = await In(sp => sp.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", person, null, [("CLERKS", "north")], []), default));
        Assert.True(directory.IsSuccess);
        var document = DistributionFlowTests.Intake.Replace("buying.intake", key, StringComparison.Ordinal)
            .Replace("\"shortestQueue\"", "\"pull\"", StringComparison.Ordinal)
            .Replace("\"groups\": [\"CLERKS\"]", "\"groups\": [\"CLERKS\"], \"scoped\": true", StringComparison.Ordinal);
        var imported = await In(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, person, default));
        Assert.True(imported.IsSuccess);
        Assert.True((await In(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, person, default))).IsSuccess);
        foreach (var (scope, businessKey) in new[] { ("north", "A"), ("south", "B"), ("south", "C") })
        {
            var start = await In(sp => sp.GetRequiredService<CaseService>().StartAsync(new(key, businessKey, scope, null, null, person, null), default));
            Assert.True(start.IsSuccess);
        }
        var visible = await In(sp => sp.GetRequiredService<TaskService>().QueuesAsync(person, null, default));
        var queue = Assert.Single(visible, q => q.DefinitionKey == key);
        Assert.Equal(("north", 1, 0), (queue.Scope, queue.Ready, queue.Held));
        var south = await In(sp => sp.GetRequiredService<TaskService>().QueuesPageAsync(person, "south", null, 1, default));
        Assert.DoesNotContain(south.Value.Items, q => q.DefinitionKey == key);
    }

    [WorkflowOracleFact]
    public async Task Two_claims_for_the_last_place_commit_one_assignment_and_absence_returns_it_once()
    {
        var person = Guid.NewGuid();
        var key = "buying.r" + Guid.NewGuid().ToString("N")[..12];
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var barrier = new SaveBarrier(db => db.ChangeTracker.Entries<WorkTask>().Any(entry =>
            entry.State == EntityState.Modified && entry.Entity.Status == WorkTaskStatus.Reserved));
        await using var app = Build(clock, barrier);
        await MigrateAsync(app);
        Task<T> Request<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(app, command);
        var document = DistributionFlowTests.Intake.Replace("buying.intake", key, StringComparison.Ordinal)
            .Replace("\"shortestQueue\"", "\"pull\"", StringComparison.Ordinal)
            .Replace("\"queue\": \"INTAKE\"", "\"queue\": \"INTAKE\", \"holderOnly\": true", StringComparison.Ordinal)
            .Replace("\"capacityPerPerson\": 2", "\"capacityPerPerson\": 1, \"returnAfterAbsence\": \"PT1M\"", StringComparison.Ordinal);
        var directory = await Request(sp => sp.GetRequiredService<DirectoryService>().UpsertAsync(
            new PersonRecord("buying", person, null, [("CLERKS", "*")], []), default));
        Assert.True(directory.IsSuccess, string.Join(", ", directory.Errors));
        var imported = await Request(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, person, default));
        Assert.True(imported.IsSuccess, string.Join(", ", imported.Errors));
        var published = await Request(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, person, default));
        Assert.True(published.IsSuccess, string.Join(", ", published.Errors));
        async Task<Guid> Start(string businessKey)
        {
            var result = await Request(sp => sp.GetRequiredService<CaseService>().StartAsync(new(key, businessKey, null, null, null, person, null), default));
            Assert.True(result.IsSuccess, string.Join(", ", result.Errors));
            return Assert.Single(result.Value.Case.Tasks).Id;
        }
        var first = await Start("A");
        var second = await Start("B");
        var cases = await Request(sp => sp.GetRequiredService<CaseService>().PageAsync(person, true, null, 1, default));
        Assert.NotNull(cases.Value.NextCursor);
        var next = await Request(sp => sp.GetRequiredService<CaseService>().PageAsync(person, true, cases.Value.NextCursor, 1, default));
        Assert.Null(next.Value.NextCursor);
        Assert.NotEqual(Assert.Single(cases.Value.Items).Id, Assert.Single(next.Value.Items).Id);
        var available = await Request(sp => sp.GetRequiredService<TaskService>().PageAsync(TaskView.Available, person, null, 1, default));
        Assert.NotNull(available.Value.NextCursor);
        var nextTask = await Request(sp => sp.GetRequiredService<TaskService>().PageAsync(TaskView.Available, person, available.Value.NextCursor, 1, default));
        Assert.NotEqual(Assert.Single(available.Value.Items).Id, Assert.Single(nextTask.Value.Items).Id);
        Assert.True((await Request(sp => sp.GetRequiredService<TaskService>().PageAsync(TaskView.Mine, person, available.Value.NextCursor, 1, default))).IsFailure);
        var results = await Task.WhenAll(new[] { first, second }.Select(id =>
            Request(sp => sp.GetRequiredService<TaskService>().ClaimAsync(id, person, default))));
        var winner = Assert.Single(results, result => result.IsSuccess).Value;
        var status = await Request(sp => sp.GetRequiredService<OperationsService>().StatusAsync(default));
        Assert.Equal(clock.GetUtcNow().UtcDateTime, status.SampledAtUtc);
        Assert.True(status.OutboxLagSeconds >= 0 && status.TimerLagSeconds >= 0);
        Assert.Equal(WorkflowErrors.Task.CapacityReached, Assert.Single(Assert.Single(results, result => result.IsFailure).Errors));
        var states = await Request(sp => sp.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking()
            .Where(task => task.DefinitionKey == key).Select(task => task.Status).ToListAsync());
        Assert.Single(states, status => status == WorkTaskStatus.Ready);
        Assert.Single(states, status => status == WorkTaskStatus.Reserved);
        var away = await Request(sp => sp.GetRequiredService<DirectoryService>().SetAvailabilityAsync(person, false, null, null, null, default));
        Assert.True(away.IsSuccess);
        var rounds = app.Services.GetRequiredService<WorkerRounds>();
        Assert.Equal(0, await rounds.ReturnAbsentAsync(default));
        clock.Advance(TimeSpan.FromMinutes(1));
        await Task.WhenAll(rounds.ReturnAbsentAsync(default), rounds.ReturnAbsentAsync(default));
        var released = await Request(sp => sp.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().SingleAsync(task => task.Id == winner.Id));
        Assert.Equal(WorkTaskStatus.Ready, released.Status);
        Assert.Null(released.Assignee);
        var events = await Request(sp => sp.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>().AsNoTracking()
            .Where(row => row.Topic == "workflow.tasks.v1" && row.MessageKey == winner.CaseId.ToString("D")).Select(row => row.EventType).ToListAsync());
        Assert.Single(events, type => type == "TaskAssigned");
        Assert.Single(events, type => type == "TaskReleased");

        Assert.True((await Request(sp => sp.GetRequiredService<DirectoryService>().SetAvailabilityAsync(person, true, null, null, null, default))).IsSuccess);
        Assert.True((await Request(sp => sp.GetRequiredService<TaskService>().ClaimAsync(winner.Id, person, default))).IsSuccess);
        Assert.True((await Request(sp => sp.GetRequiredService<DirectoryService>().SetAvailabilityAsync(person, false, null, null, null, default))).IsSuccess);
        clock.Advance(TimeSpan.FromMinutes(1));
        var completion = Request(sp => sp.GetRequiredService<TaskService>().CompleteAsync(winner.Id, person, new("CHECKED", null, null, null), default));
        var absence = Request(sp => sp.GetRequiredService<TaskService>().ReturnAbsentAsync(winner.Id, winner.CaseId, person, default));
        await Task.WhenAll(completion, absence);
        Assert.NotEqual((await completion).IsSuccess, await absence);
        var final = await Request(sp => sp.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().SingleAsync(task => task.Id == winner.Id));
        Assert.Equal(await absence ? WorkTaskStatus.Ready : WorkTaskStatus.Completed, final.Status);
    }

    [WorkflowOracleFact]
    public async Task Repair_after_restart_replays_the_accepted_job_result_on_the_original_visit()
    {
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        var owner = Guid.NewGuid();
        var key = "buying.f" + Guid.NewGuid().ToString("N")[..12];
        var document = SampleDocuments.Settlement.Replace("buying.settlement", key, StringComparison.Ordinal)
            .Replace("\"receipt\": {", "\"score\": { \"type\": \"number\" }, \"receipt\": {", StringComparison.Ordinal)
            .Replace("\"trigger\": \"jobCompleted\", \"order\": 1", """
                "trigger": "jobCompleted", "order": 1, "effects": [{ "do": "setPriority", "value": { "$": "vars.score" } }]
                """, StringComparison.Ordinal);
        Guid caseId;
        Guid incidentId;
        Guid jobId;
        const string result = """{"reference":"bank-17"}""";
        await using (var host = Build(clock))
        {
            await MigrateAsync(host);
            Task<T> In<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(host, command);
            var imported = await In(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, owner, default));
            Assert.True(imported.IsSuccess, string.Join(", ", imported.Errors));
            var published = await In(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, owner, default));
            Assert.True(published.IsSuccess, string.Join(", ", published.Errors));
            var started = await In(sp => sp.GetRequiredService<CaseService>().StartAsync(new(key, "PAYMENT", null, null, null, owner, null), default));
            Assert.True(started.IsSuccess, string.Join(", ", started.Errors));
            caseId = started.Value.Case.Id;
            var moved = await In(sp => sp.GetRequiredService<CaseService>().MoveAsync(caseId, "PAY", "Test payment", owner, null, default));
            Assert.True(moved.IsSuccess, string.Join(", ", moved.Errors));
            jobId = await In(sp => sp.GetRequiredService<WorkflowDbContext>().Jobs.Where(j => j.CaseId == caseId).Select(j => j.Id).SingleAsync());
            var accepted = await In(sp => sp.GetRequiredService<JobService>().CompleteAsync(jobId, result, null, default));
            Assert.True(accepted.IsSuccess, string.Join(", ", accepted.Errors));
            var stuck = await In(sp => sp.GetRequiredService<CaseService>().GetAsync(caseId, owner, default));
            Assert.Equal("Faulted", stuck.Value.Status);
            incidentId = Assert.Single(stuck.Value.Incidents).Id;
        }

        await using var restarted = Build(clock);
        Task<T> After<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(restarted, command);
        var refused = await After(sp => sp.GetRequiredService<OperationsService>().ResolveIncidentAsync(incidentId, owner, default));
        Assert.Equal(WorkflowErrors.Incident.StillFailing.Code, Assert.Single(refused.Errors).Code);
        var updated = await After(sp => sp.GetRequiredService<CaseService>().SetVariablesAsync(caseId, """{"score":7}""", owner, null, default));
        Assert.True(updated.IsSuccess, string.Join(", ", updated.Errors));
        var replayed = await After(sp => sp.GetRequiredService<OperationsService>().ResolveIncidentAsync(incidentId, owner, default));
        Assert.True(replayed.IsSuccess, string.Join(", ", replayed.Errors));
        var repeated = await After(sp => sp.GetRequiredService<OperationsService>().ResolveIncidentAsync(incidentId, owner, default));
        Assert.True(repeated.IsSuccess, string.Join(", ", repeated.Errors));
        var done = await After(sp => sp.GetRequiredService<CaseService>().GetAsync(caseId, owner, default));
        Assert.Equal(("Completed", "PAID", 7), (done.Value.Status, done.Value.Outcome, done.Value.Priority));
        Assert.Equal(result, await After(sp => sp.GetRequiredService<WorkflowDbContext>().Jobs.Where(j => j.Id == jobId).Select(j => j.Result).SingleAsync()));
        Assert.Equal(1, await After(sp => sp.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .CountAsync(row => row.MessageKey == caseId.ToString("D") && row.EventType == "CaseCompleted")));
    }

    [WorkflowOracleFact]
    public async Task Concurrent_starts_return_one_case_and_expired_job_lease_is_fenced()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        var starter = Guid.NewGuid();
        var key = "buying.j" + Guid.NewGuid().ToString("N")[..12];
        var barrier = new SaveBarrier(db => db.ChangeTracker.Entries<WorkflowCase>().Any(e => e.State == EntityState.Added));
        await using var host = Build(time, barrier);
        await MigrateAsync(host);
        Task<T> In<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(host, command);
        var document = SampleDocuments.Settlement.Replace("buying.settlement", key, StringComparison.Ordinal)
            .Replace("buying.pay", key, StringComparison.Ordinal);
        var imported = await In(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, starter, default));
        Assert.True(imported.IsSuccess, string.Join(", ", imported.Errors));
        var published = await In(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, starter, default));
        Assert.True(published.IsSuccess, string.Join(", ", published.Errors));
        var input = new StartCaseInput(key, "ORDER-1", null, null, null, starter, null);
        var starts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => In(sp => sp.GetRequiredService<CaseService>().StartAsync(input, default))));
        Assert.All(starts, s => Assert.True(s.IsSuccess, string.Join(", ", s.Errors)));
        Assert.Single(starts, s => s.Value.Created);
        var id = Assert.Single(starts.Select(s => s.Value.Case.Id).Distinct());
        var hidden = await In(sp => sp.GetRequiredService<CaseService>().StartAsync(input with { Starter = Guid.NewGuid() }, default));
        Assert.Equal(WorkflowErrors.Case.NotFound, Assert.Single(hidden.Errors));
        var moved = await In(sp => sp.GetRequiredService<CaseService>().MoveAsync(id, "PAY", "Confirm payment", starter, null, default));
        Assert.True(moved.IsSuccess, string.Join(", ", moved.Errors));
        var leases = await Task.WhenAll(new[] { "worker-a", "worker-b" }.Select(worker =>
            In(sp => sp.GetRequiredService<JobService>().ActivateAsync([key], 1, 30, worker, default))));
        var first = Assert.Single(leases.SelectMany(batch => batch.Value.Jobs));
        time.Advance(TimeSpan.FromSeconds(31));
        var next = await In(sp => sp.GetRequiredService<JobService>().ActivateAsync([key], 1, 30, "replacement", default));
        var replacement = Assert.Single(next.Value.Jobs);
        Assert.NotEqual(first.LeaseToken, replacement.LeaseToken);
        var stale = await In(sp => sp.GetRequiredService<JobService>().ExtendAsync(first.Id, first.LeaseToken!.Value, 60, default));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single(stale.Errors));
        var timer = await In(sp => sp.GetRequiredService<WorkflowDbContext>().Timers.AsNoTracking()
            .SingleAsync(t => t.CaseId == id && t.Status == TimerStatus.Pending && t.Kind == TimerKind.JobTimeout));
        time.Advance(timer.DueAt - time.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(1));
        var now = time.GetUtcNow().UtcDateTime;
        var claims = await Task.WhenAll(new[] { "timer-a", "timer-b" }.Select(async worker =>
            (Worker: worker, Rows: await In(sp => sp.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync(worker, now, now.AddSeconds(5), 200, default)))));
        var firstTimer = Assert.Single(claims, claim => claim.Rows.Any(r => r.TimerId == timer.Id));
        time.Advance(TimeSpan.FromSeconds(6));
        now = time.GetUtcNow().UtcDateTime;
        var taken = await In(sp => sp.GetRequiredService<IWorkflowStore>().ClaimDueTimersAsync("recovery", now, now.AddSeconds(5), 200, default));
        Assert.Contains(taken, entry => entry.TimerId == timer.Id);
        var oldTimer = await In(sp => sp.GetRequiredService<TimerService>().FireAsync(id, timer.Id, default, firstTimer.Worker));
        Assert.Equal(WorkflowErrors.Job.LeaseLost, Assert.Single(oldTimer.Errors));
        var fired = await In(sp => sp.GetRequiredService<TimerService>().FireAsync(id, timer.Id, default, "recovery"));
        Assert.True(fired.IsSuccess, string.Join(", ", fired.Errors));
        Assert.False(await In(sp => sp.GetRequiredService<WorkflowDbContext>().Timers.AnyAsync(t => t.Id == timer.Id && t.Status == TimerStatus.Pending)));
        Assert.Equal(1, await In(sp => sp.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .CountAsync(e => e.MessageKey == id.ToString("D") && e.EventType == "CaseStarted")));
    }

    [WorkflowOracleFact]
    public async Task A_broadcast_fault_holds_the_receiver_and_delivers_each_sibling_copy_once()
    {
        var key = "buying.m" + Guid.NewGuid().ToString("N")[..12];
        var starter = Guid.NewGuid();
        var clock = new ManualTime(DateTimeOffset.UtcNow);
        await using var host = Build(clock);
        await MigrateAsync(host);
        Task<T> In<T>(Func<IServiceProvider, Task<T>> command) => RequestAsync(host, command);
        var document = $$$$"""
            {
              "schemaVersion":1,"key":"{{{{key}}}}","owner":"buying","name":{"en":"Checks","ar":"فحوص"},
              "variables":{"priority":{"type":"number"}},"messages":[{"name":"received"}],
              "steps":[
                {"code":"START","kind":"start","name":{"en":"Start","ar":"بدء"}},
                {"code":"CHECKS","kind":"fork","name":{"en":"Checks","ar":"فحوص"},"branches":[{"code":"FIRST","start":"ONE"},{"code":"SECOND","start":"TWO"}],"join":"all"},
                {"code":"ONE","kind":"wait","name":{"en":"First check","ar":"الفحص الأول"}},
                {"code":"TWO","kind":"wait","name":{"en":"Second check","ar":"الفحص الثاني"}},
                {"code":"ONE_DONE","kind":"end","name":{"en":"First done","ar":"اكتمل الأول"},"outcome":"DONE"},
                {"code":"TWO_DONE","kind":"end","name":{"en":"Second done","ar":"اكتمل الثاني"},"outcome":"DONE"},
                {"code":"DONE","kind":"end","name":{"en":"Done","ar":"تم"},"outcome":"DONE"}],
              "transitions":[
                {"code":"BEGIN","from":"START","to":"CHECKS","trigger":"automatic","order":1},
                {"code":"FIRST_OK","from":"ONE","to":"ONE_DONE","trigger":"message","message":"received","order":1,"effects":[{"do":"setPriority","value":{"$":"vars.priority"}}]},
                {"code":"SECOND_OK","from":"TWO","to":"TWO_DONE","trigger":"message","message":"received","order":1},
                {"code":"JOINED","from":"CHECKS","to":"DONE","trigger":"joined","order":1}]
            }
            """;
        var imported = await In(sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, starter, default));
        Assert.True(imported.IsSuccess, string.Join(", ", imported.Errors));
        var published = await In(sp => sp.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, starter, default));
        Assert.True(published.IsSuccess, string.Join(", ", published.Errors));
        var started = await In(sp => sp.GetRequiredService<CaseService>().StartAsync(new(key, "X", null, null, null, starter, null), default));
        Assert.True(started.IsSuccess, string.Join(", ", started.Errors));
        var id = started.Value.Case.Id;
        var message = new MessageInput(Guid.NewGuid(), "received", id, null, null, null, "{}", null, "buying");
        var accepted = await In(sp => sp.GetRequiredService<MessageService>().DeliverAsync(message, default));
        Assert.True(accepted.IsSuccess, string.Join(", ", accepted.Errors));
        var branch = await In(sp => sp.GetRequiredService<WorkflowDbContext>().Cases.AsNoTracking()
            .SingleAsync(c => c.RootCaseId == id && c.BranchCode == "FIRST"));
        Assert.Equal(CaseStatus.Faulted, branch.Status);
        var incident = await In(sp => sp.GetRequiredService<WorkflowDbContext>().Incidents.SingleAsync(i => i.CaseId == branch.Id));
        await host.Services.GetRequiredService<WorkerRounds>().OfferKeptMessagesAsync(default);
        var sibling = await In(sp => sp.GetRequiredService<WorkflowDbContext>().Cases.SingleAsync(c => c.RootCaseId == id && c.BranchCode == "SECOND"));
        Assert.Equal(CaseStatus.Completed, sibling.Status);
        var fix = await In(sp => sp.GetRequiredService<CaseService>().SetVariablesAsync(branch.Id, """{"priority":3}""", starter, null, default));
        Assert.True(fix.IsSuccess);
        var repair = await In(sp => sp.GetRequiredService<OperationsService>().ResolveIncidentAsync(incident.Id, starter, default));
        Assert.True(repair.IsSuccess, string.Join(", ", repair.Errors));
        Assert.Equal(CaseStatus.Completed, await In(sp => sp.GetRequiredService<WorkflowDbContext>().Cases.Where(c => c.Id == id).Select(c => c.Status).SingleAsync()));
        Assert.Equal(2, await In(sp => sp.GetRequiredService<WorkflowDbContext>().History.CountAsync(h =>
            h.Kind == HistoryKind.MessageApplied && h.RefId == message.MessageId)));
    }

    [WorkflowOracleFact]
    public async Task Concurrent_imports_share_the_draft_and_only_one_publisher_commits()
    {
        var key = "buying.i" + Guid.NewGuid().ToString("N")[..12];
        var owner = Guid.NewGuid();
        var gate = new SaveBarrier(db => db.ChangeTracker.Entries<Workflow.Domain.Definitions.Definition>().Any(entry => entry.State == EntityState.Added));
        var publish = new SaveBarrier(db => db.ChangeTracker.Entries<Workflow.Domain.Definitions.Definition>().Any(entry => entry.State == EntityState.Modified));
        await using var app = Build(new ManualTime(DateTimeOffset.UtcNow), gate, publish);
        await MigrateAsync(app);
        var document = SampleDocuments.Settlement.Replace("buying.settlement", key, StringComparison.Ordinal);
        var commands = Enumerable.Range(0, 2).Select(_ =>
            RequestAsync(app, sp => sp.GetRequiredService<DefinitionService>().ImportAsync(document, null, owner, default)));
        var imports = await Task.WhenAll(commands);
        Assert.All(imports, result => Assert.True(result.IsSuccess, string.Join(", ", result.Errors)));
        var id = Assert.Single(imports.Select(r => r.Value.Definition.Id).Distinct());
        Assert.Equal(1, await RequestAsync(app, sp => sp.GetRequiredService<WorkflowDbContext>().Definitions.CountAsync(d => d.Key == key)));
        var publications = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => RequestAsync(app,
            sp => sp.GetRequiredService<DefinitionService>().PublishAsync(id, owner, default))));
        Assert.Single(publications, r => r.IsSuccess);
        Assert.Equal(WorkflowErrors.Definition.PublishConflict, Assert.Single(Assert.Single(publications, r => r.IsFailure).Errors));
        Assert.Equal(1, await RequestAsync(app, sp => sp.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .CountAsync(row => row.MessageKey == key && row.EventType == "DefinitionPublished")));
    }

    private static WebApplication Build(ManualTime clock, params IInterceptor[] interceptors)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kafka:BootstrapServers"] = "kafka.invalid:9092",
            ["Authentication:Authority"] = "https://identity.invalid/",
        });
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.AddWorkflowService((_, options) => options.UseOracle(Environment.GetEnvironmentVariable(WorkflowOracleFactAttribute.Connection),
            oracle => oracle.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion23)
                .MigrationsHistoryTable("__EFMigrationsHistory", WorkflowDbContext.Schema)).AddInterceptors(interceptors));
        return builder.Build();
    }

    private static async Task<T> RequestAsync<T>(WebApplication app, Func<IServiceProvider, Task<T>> command)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await command(scope.ServiceProvider);
    }

    private static Task MigrateAsync(WebApplication app) =>
        RequestAsync(app, async sp =>
        {
            await sp.GetRequiredService<WorkflowDbContext>().Database.MigrateAsync();
            return true;
        });

    private sealed class SaveBarrier(Func<DbContext, bool> matches) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (matches(eventData.Context!))
            {
                if (Interlocked.Increment(ref _count) == 2) _bothReady.TrySetResult();
                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
            return result;
        }
    }
}
