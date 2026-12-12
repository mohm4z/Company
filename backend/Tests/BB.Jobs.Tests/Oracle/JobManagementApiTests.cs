using System.Net;
using BB.Domain.Errors;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BB.Application.Paging;
using BB.Jobs.Definitions;
using BB.Jobs.Errors;
using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Jobs.Scheduling;
using BB.Jobs.Tests.Support;
using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// The management API (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11) end to end on Oracle: a worker of the test service with
/// its endpoints on a test server, the real Hangfire server, history, idempotency store and audit outbox. Each test has
/// its own table prefix and drops it.
/// </summary>
public sealed partial class JobManagementApiTests(ITestOutputHelper output)
{
    private const string Work = "test.api.work";
    private const string Wait = "test.api.wait";
    private const string Recurring = "test.api.recurring";
    private const string ScheduleOnly = "test.api.schedule-only";
    private const string Base = "/jobs/test";

    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Guid Viewer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Operator = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Nobody = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [OracleFact]
    public async Task Requests_need_a_token_the_right_permission_and_the_worker_s_own_service()
    {
        await using var host = await CreateAsync();

        // 401 without a token, 403 without a permission.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Get, $"{Base}/summary", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Get, $"{Base}/summary", Nobody)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{Work}/runs", null, new { }, Key())).StatusCode);

        // View reads, but does not act; Manage does both.
        foreach (var path in new[] { "/summary", "/definitions", $"/definitions/{Work}", "/runs" })
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, Base + path, Viewer)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(host, HttpMethod.Get, Base + path, Operator)).StatusCode);
        }

        foreach (var path in new[] { $"/definitions/{Work}/runs", $"/definitions/{Recurring}/pause", $"/definitions/{Recurring}/resume", "/runs/1/retry", "/runs/1/cancel" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(host, HttpMethod.Post, Base + path, Viewer, new { }, Key())).StatusCode);
        }

        // Another service's route: 404, for reads and actions alike.
        var other = await SendAsync(host, HttpMethod.Get, "/jobs/sales/summary", Operator);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal("application/problem+json", other.Content.Headers.ContentType?.MediaType);
        Assert.Contains(JobErrorCodes.Service.NotFound.Code, await other.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(host, HttpMethod.Post, $"/jobs/sales/definitions/{Work}/runs", Operator, new { }, Key())).StatusCode);

        // Unknown definition and run: 404 problem details.
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, $"{Base}/definitions/test.api.nope", Viewer), HttpStatusCode.NotFound, JobErrorCodes.Definition.NotFound.Code);
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, $"{Base}/runs/999999", Viewer), HttpStatusCode.NotFound, JobErrorCodes.Run.NotFound.Code);
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Post, $"{Base}/runs/999999/retry", Operator, new { }, Key()), HttpStatusCode.NotFound, JobErrorCodes.Run.NotFound.Code);

        // Every POST needs an Idempotency-Key.
        foreach (var path in new[] { $"/definitions/{Work}/runs", $"/definitions/{Recurring}/pause", $"/definitions/{Recurring}/resume", "/runs/1/retry", "/runs/1/cancel" })
        {
            var response = await SendAsync(host, HttpMethod.Post, Base + path, Operator, new { });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(PlatformErrorCodes.Idempotency.KeyRequired.Code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        Assert.Empty(await host.WithDbAsync(db => db.Set<JobRun>().ToListAsync()));
    }

    [OracleFact]
    public async Task Definitions_describe_schedule_input_fields_last_run_and_the_caller_s_actions()
    {
        await using var host = await CreateAsync();
        await WaitRegisteredAsync(host, Recurring);

        var asViewer = await GetAsync<List<JobDefinitionDto>>(host, $"{Base}/definitions", Viewer);
        Assert.Equal([Recurring, ScheduleOnly, Wait, Work, "test.jobs.history-purge"], asViewer.Select(d => d.Id));
        Assert.All(asViewer, d => Assert.Equal(new JobDefinitionActionsDto(false, false, false, false), d.Actions));

        var work = asViewer.Single(d => d.Id == Work);
        Assert.Equal(JobKind.OnDemand, work.Kind);
        Assert.Null(work.Cron);
        Assert.Null(work.NextRunAtUtc);
        Assert.Null(work.LastRun);
        Assert.Equal("عمل", work.NameAr);
        var items = work.InputFields.Single(f => f.Name == "items");
        Assert.Equal(("integer", false, false, 3, (double?)0, (double?)1000), (items.Type, items.Required, items.Nullable, items.Default!.Value.GetInt32(), items.Minimum, items.Maximum));
        var safeFailure = work.InputFields.Single(f => f.Name == "safeFailure");
        Assert.Equal(("boolean", false), (safeFailure.Type, safeFailure.Default!.Value.GetBoolean()));
        Assert.Equal(["items", "delayMs", "failTimes", "safeFailure"], work.InputFields.Select(f => f.Name));

        var purge = asViewer.Single(d => d.Id == "test.jobs.history-purge");
        var days = purge.InputFields.Single(f => f.Name == "olderThanDays");
        Assert.Equal(("integer", false, true, (double?)1, (double?)3650), (days.Type, days.Required, days.Nullable, days.Minimum, days.Maximum));

        var recurring = asViewer.Single(d => d.Id == Recurring);
        Assert.Equal((JobKind.Recurring, "0 0 1 1 *", "UTC", false), (recurring.Kind, recurring.Cron, recurring.TimeZone, recurring.Paused));
        Assert.Equal(new DateTime(DateTime.UtcNow.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc), recurring.NextRunAtUtc);

        var asOperator = await GetAsync<List<JobDefinitionDto>>(host, $"{Base}/definitions", Operator);
        Assert.Equal(new JobDefinitionActionsDto(true, true, false, false), asOperator.Single(d => d.Id == Work).Actions);
        Assert.Equal(new JobDefinitionActionsDto(true, true, true, false), asOperator.Single(d => d.Id == Recurring).Actions);
        Assert.Equal(new JobDefinitionActionsDto(false, false, true, false), asOperator.Single(d => d.Id == ScheduleOnly).Actions);

        // After a run, the definition shows it as its last run.
        var accepted = await StartAsync(host, Work, new { items = 1 });
        await host.WaitForRunAsync(accepted.RunId, JobRunState.Succeeded, Slow);
        var one = await GetAsync<JobDefinitionDto>(host, $"{Base}/definitions/{Work}", Viewer);
        Assert.Equal(accepted.RunId, one.LastRun?.RunId);
        Assert.Equal(JobRunState.Succeeded, one.LastRun?.State);
        Assert.NotNull(one.LastRun?.FinishedAtUtc);
    }

    [OracleFact]
    public async Task Run_now_is_accepted_once_per_key_and_its_details_show_progress_events_and_attempts()
    {
        await using var host = await CreateAsync();
        var key = Key();

        var first = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{Work}/runs", Operator, new { input = new { items = 4 } }, key);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var accepted = (await first.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!;
        Assert.Equal($"/jobs/test/runs/{accepted.RunId}", accepted.StatusUrl);
        Assert.Equal(accepted.StatusUrl, first.Headers.Location?.OriginalString);

        // Same key, same request: the same run, replayed; same key, another request: 422; nothing else was created.
        var again = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{Work}/runs", Operator, new { input = new { items = 4 } }, key);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.Equal(accepted.RunId, (await again.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId);
        Assert.Equal("true", again.Headers.GetValues("Idempotent-Replayed").Single());
        var mismatch = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{Work}/runs", Operator, new { input = new { items = 5 } }, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);

        var run = await host.WaitForRunAsync(accepted.RunId, JobRunState.Succeeded, Slow);
        Assert.Single(await host.WithDbAsync(db => db.Set<JobRun>().ToListAsync()));
        Assert.Equal(Operator.ToString(), run.RequestedBy);

        var details = await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Viewer);
        Assert.Equal((Work, "Work", JobTrigger.Manual, JobRunState.Succeeded, Operator.ToString()), (details.DefinitionId, details.DefinitionName, details.Trigger, details.State, details.RequestedBy));
        Assert.Equal((1, 1), (details.Attempt, details.MaxAttempts));
        Assert.Equal(("items", 4L, (long?)4L), (details.Progress?.Step, details.Progress?.Done, details.Progress?.Total));
        Assert.Equal(4, details.Input?.GetProperty("items").GetInt32());
        Assert.Equal(run.OperationId, details.OperationId);
        Assert.Matches("^[0-9a-f]{32}$", details.TraceId!);
        Assert.NotNull(details.ServerName);
        Assert.Equal([JobRunState.Queued, JobRunState.Running, JobRunState.Succeeded], details.Events.Select(e => e.State));
        var attempt = Assert.Single(details.Attempts);
        Assert.Equal((1, JobRunState.Succeeded), (attempt.Attempt, attempt.Outcome));
        Assert.Equal(new JobRunActionsDto(false, false), details.Actions);

        // The list shows it too.
        var page = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs", Viewer);
        Assert.Equal(accepted.RunId, Assert.Single(page.Items).RunId);

        // One audit entry: the operator ran it.
        var audit = Assert.Single(await AuditAsync(host));
        Assert.Equal(("JobRun", accepted.RunId, Work, "Created"), (audit.EntityType, audit.EntityId, audit.EntityLabel, audit.Operation));
        Assert.Equal(("User", Operator), (audit.ActorType, audit.ActorId));
        Assert.Equal("RunNow", audit.Facts["Action"]);
        Assert.Equal("Accepted", audit.Facts["Outcome"]);
        Assert.Equal(Work, audit.Facts["Definition"]);
        Assert.Equal("Manual", audit.Facts["Trigger"]);
        Assert.Contains("\"items\":4", audit.Facts["Input"], StringComparison.Ordinal);
    }

    [OracleFact]
    public async Task Invalid_input_and_times_are_rejected_with_field_errors_and_nothing_runs()
    {
        await using var host = await CreateAsync();

        await AssertFieldErrorAsync(host, new { input = new { items = 5000 } }, "input.items", "between 0 and 1000");
        await AssertFieldErrorAsync(host, new { input = new { items = "5" } }, "input.items", "not a valid integer");
        await AssertFieldErrorAsync(host, new { input = new { itemz = 5 } }, "input.itemz", "not a field");
        await AssertFieldErrorAsync(host, new { input = new { items = (int?)null } }, "input.items", "cannot be null");
        await AssertFieldErrorAsync(host, new { input = new[] { 1, 2 } }, "input", "JSON object");
        await AssertFieldErrorAsync(host, new { runAtUtc = DateTimeOffset.UtcNow.AddHours(-1) }, "RunAtUtc", "past");
        await AssertFieldErrorAsync(host, new { runAtUtc = DateTimeOffset.UtcNow.AddYears(2) }, "RunAtUtc", "a year ahead");

        // A definition that only runs on its schedule.
        var scheduleOnly = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{ScheduleOnly}/runs", Operator, new { }, Key());
        await AssertProblemAsync(scheduleOnly, HttpStatusCode.Conflict, JobErrorCodes.Definition.ManualRunDisabled.Code);

        Assert.Empty(await host.WithDbAsync(db => db.Set<JobRun>().ToListAsync()));

        // Each rejection is audited, with its reason.
        var audits = await AuditAsync(host);
        Assert.Equal(8, audits.Count);
        Assert.All(audits, a => Assert.Equal(("Rejected", "Updated", "JobDefinition"), (a.Facts["Outcome"], a.Operation, a.EntityType)));
        Assert.Contains("input.items", audits[0].Facts["Reason"], StringComparison.Ordinal);
        Assert.Equal(ScheduleOnly, audits[^1].EntityId);
    }

    [OracleFact]
    public async Task Run_at_is_scheduled_and_cancel_and_retry_follow_the_state_rules()
    {
        await using var host = await CreateAsync();

        var accepted = await StartAsync(host, Work, new { items = 2 }, DateTimeOffset.UtcNow.AddHours(1));
        var scheduled = await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Operator);
        Assert.Equal((JobRunState.Scheduled, JobTrigger.Scheduled), (scheduled.State, scheduled.Trigger));
        Assert.NotNull(scheduled.ScheduledForUtc);
        Assert.Equal(new JobRunActionsDto(false, true), scheduled.Actions);

        // Retry needs Failed or Cancelled.
        await AssertProblemAsync(await PostAsync(host, $"{Base}/runs/{accepted.RunId}/retry"), HttpStatusCode.Conflict, JobErrorCodes.Run.NotRetryable.Code);

        // Cancel a scheduled run; a second cancel is a conflict.
        var cancel = await PostAsync(host, $"{Base}/runs/{accepted.RunId}/cancel");
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        Assert.Equal(accepted.RunId, (await cancel.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId);
        var cancelled = await host.WaitForRunAsync(accepted.RunId, JobRunState.Cancelled, Slow);
        await AssertProblemAsync(await PostAsync(host, $"{Base}/runs/{accepted.RunId}/cancel"), HttpStatusCode.Conflict, JobErrorCodes.Run.NotCancellable.Code);
        Assert.Equal(new JobRunActionsDto(true, false), (await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Operator)).Actions);
        Assert.Equal(new JobRunActionsDto(false, false), (await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Viewer)).Actions);

        // Retry the cancelled run: it runs now, with the same run id and operation id.
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(host, $"{Base}/runs/{accepted.RunId}/retry")).StatusCode);
        var retried = await host.WaitForRunAsync(accepted.RunId, JobRunState.Succeeded, Slow);
        Assert.Equal(cancelled.OperationId, retried.OperationId);
        Assert.Contains(host.Recorder.Finished, s => s.RunId == accepted.RunId && s.OperationId == cancelled.OperationId);

        // Succeeded: neither retry nor cancel.
        await AssertProblemAsync(await PostAsync(host, $"{Base}/runs/{accepted.RunId}/retry"), HttpStatusCode.Conflict, JobErrorCodes.Run.NotRetryable.Code);
        await AssertProblemAsync(await PostAsync(host, $"{Base}/runs/{accepted.RunId}/cancel"), HttpStatusCode.Conflict, JobErrorCodes.Run.NotCancellable.Code);

        var events = (await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Viewer)).Events;
        Assert.Equal([JobRunState.Scheduled, JobRunState.Cancelled, JobRunState.Queued, JobRunState.Running, JobRunState.Succeeded], events.Select(e => e.State));
        Assert.Equal($"Cancelled by {Operator}", events[1].Reason);
        Assert.Equal($"Retried by {Operator}", events[2].Reason);

        var audits = await AuditAsync(host);
        Assert.Equal(
            [("RunAt", "Accepted"), ("Retry", "Rejected"), ("Cancel", "Accepted"), ("Cancel", "Rejected"), ("Retry", "Accepted"), ("Retry", "Rejected"), ("Cancel", "Rejected")],
            audits.Select(a => (a.Facts["Action"], a.Facts["Outcome"])));
        Assert.All(audits, a => Assert.Equal(("JobRun", accepted.RunId), (a.EntityType, a.EntityId)));
        Assert.Equal(("Scheduled", "Cancelled"), audits[2].StateChange);
        Assert.Equal(("Cancelled", "Queued"), audits[4].StateChange);
    }

    [OracleFact]
    public async Task A_failed_run_shows_an_error_id_and_a_safe_message_only_and_retry_keeps_its_ids()
    {
        await using var host = await CreateAsync();

        var accepted = await StartAsync(host, Work, new { failTimes = 1 });
        var failed = await host.WaitForRunAsync(accepted.RunId, JobRunState.Failed, Slow);

        var response = await SendAsync(host, HttpMethod.Get, accepted.StatusUrl, Operator);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("hunter2", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("StackTrace", raw, StringComparison.OrdinalIgnoreCase);
        var details = JsonSerializer.Deserialize<JobRunDetailsDto>(raw, Json)!;
        Assert.Equal(JobRunState.Failed, details.State);
        Assert.Matches(ErrorIdPattern(), details.ErrorId!);
        Assert.Equal(PlatformErrorCodes.Unexpected.Code, details.ErrorCode);
        Assert.Equal("The job failed with InvalidOperationException; the details are in the logs under the error id.", details.ErrorMessage);
        var attempt = Assert.Single(details.Attempts);
        Assert.Equal((JobRunState.Failed, details.ErrorId), (attempt.Outcome, attempt.ErrorId));
        Assert.Equal(new JobRunActionsDto(true, false), details.Actions);

        // The list carries the error id and message too.
        var listed = Assert.Single((await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?state=Failed", Viewer)).Items);
        Assert.Equal((details.ErrorId, details.ErrorCode, details.ErrorMessage), (listed.ErrorId, listed.ErrorCode, listed.ErrorMessage));

        // Retry: same run id and operation id, a second attempt, which succeeds.
        var retry = await PostAsync(host, $"{Base}/runs/{accepted.RunId}/retry");
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        Assert.Equal(accepted.StatusUrl, (await retry.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.StatusUrl);
        var succeeded = await host.WaitForRunAsync(accepted.RunId, JobRunState.Succeeded, Slow);
        Assert.Equal((failed.OperationId, 2), (succeeded.OperationId, succeeded.Attempt));
        var after = await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Viewer);
        Assert.Equal([JobRunState.Failed, JobRunState.Succeeded], after.Attempts.Select(a => a.Outcome!.Value));
        Assert.Null(after.ErrorId);
        Assert.Null(after.ErrorCode);
        Assert.Equal(1, await host.WithDbAsync(db => db.Set<JobRun>().CountAsync()));
    }

    [OracleFact]
    public async Task Cancelling_a_running_run_fires_its_token()
    {
        await using var host = await CreateAsync();

        var accepted = await StartAsync(host, Wait, new { ms = 60_000 });
        await host.WaitForRunAsync(accepted.RunId, JobRunState.Running, Slow);
        Assert.Equal(new JobRunActionsDto(false, true), (await GetAsync<JobRunDetailsDto>(host, accepted.StatusUrl, Operator)).Actions);

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(host, $"{Base}/runs/{accepted.RunId}/cancel")).StatusCode);

        await Eventually.WaitAsync(() => host.Recorder.Cancelled.Any(s => s.RunId == accepted.RunId), Slow, () => "the job to see its token cancelled");
        var run = await host.WaitForRunAsync(accepted.RunId, JobRunState.Cancelled, Slow);
        Assert.Null(run.ErrorId);
        Assert.DoesNotContain(host.Recorder.Finished, s => s.RunId == accepted.RunId);
        var audit = (await AuditAsync(host))[^1];
        Assert.Equal(("Cancel", "Accepted", ("Running", "Cancelled")), (audit.Facts["Action"], audit.Facts["Outcome"], audit.StateChange));
    }

    [OracleFact]
    public async Task Pause_and_resume_change_the_schedule_and_survive_a_registrar_sync()
    {
        await using var host = await CreateAsync();
        await WaitRegisteredAsync(host, Recurring);
        var sync = host.Services.GetRequiredService<IRecurringJobSync>();

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, $"{Base}/definitions/{Recurring}/pause")).StatusCode);
        Assert.DoesNotContain(Recurring, RecurringIds(host));
        var schedule = await host.WithDbAsync(db => db.Set<JobSchedule>().SingleAsync(s => s.DefinitionId == Recurring));
        Assert.Equal((true, Operator.ToString()), (schedule.Paused, schedule.ChangedBy));
        var paused = await GetAsync<JobDefinitionDto>(host, $"{Base}/definitions/{Recurring}", Operator);
        Assert.Equal((true, Operator.ToString(), (DateTime?)null), (paused.Paused, paused.PausedBy, paused.NextRunAtUtc));
        Assert.NotNull(paused.PausedAtUtc);
        Assert.Equal(new JobDefinitionActionsDto(true, true, false, true), paused.Actions);

        // Another replica's (or a restarted pod's) registration keeps it paused; pausing again changes nothing.
        await sync.SyncAsync(CancellationToken.None);
        Assert.DoesNotContain(Recurring, RecurringIds(host));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, $"{Base}/definitions/{Recurring}/pause")).StatusCode);
        Assert.DoesNotContain(Recurring, RecurringIds(host));

        // Resume: scheduled again, and it stays so after a sync.
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(host, $"{Base}/definitions/{Recurring}/resume")).StatusCode);
        Assert.Contains(Recurring, RecurringIds(host));
        await sync.SyncAsync(CancellationToken.None);
        Assert.Contains(Recurring, RecurringIds(host));
        var resumed = await GetAsync<JobDefinitionDto>(host, $"{Base}/definitions/{Recurring}", Operator);
        Assert.Equal((false, (string?)null), (resumed.Paused, resumed.PausedBy));
        Assert.NotNull(resumed.NextRunAtUtc);
        Assert.False((await host.WithDbAsync(db => db.Set<JobSchedule>().SingleAsync(s => s.DefinitionId == Recurring))).Paused);

        // On-demand definitions have no schedule.
        await AssertProblemAsync(await PostAsync(host, $"{Base}/definitions/{Work}/pause"), HttpStatusCode.Conflict, JobErrorCodes.Definition.NotRecurring.Code);
        await AssertProblemAsync(await PostAsync(host, $"{Base}/definitions/{Work}/resume"), HttpStatusCode.Conflict, JobErrorCodes.Definition.NotRecurring.Code);

        var audits = await AuditAsync(host);
        Assert.Equal(
            [("Pause", "Accepted"), ("Pause", "NoChange"), ("Resume", "Accepted"), ("Pause", "Rejected"), ("Resume", "Rejected")],
            audits.Select(a => (a.Facts["Action"], a.Facts["Outcome"])));
        Assert.Equal(("JobSchedule", Recurring), (audits[0].EntityType, audits[0].EntityId));
        Assert.Equal(("false", "true"), audits[0].Changes.Single(c => c.Property == "Paused") is var p ? (p.OldValue, p.NewValue) : default);
    }

    [OracleFact]
    public async Task Runs_are_listed_newest_first_with_paging_and_filters_and_counted_in_the_summary()
    {
        await using var host = await CreateAsync();
        var scheduler = host.Services.GetRequiredService<IJobScheduler>();
        var start = DateTimeOffset.UtcNow.AddSeconds(-1);

        var manual = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            manual.Add((await StartAsync(host, Work, new { items = 0 })).RunId);
        }

        var failed = (await StartAsync(host, Work, new { failTimes = 1, items = 0 })).RunId;
        var later = (await StartAsync(host, Work, new { items = 0 }, DateTimeOffset.UtcNow.AddHours(2))).RunId;
        var waiting = scheduler.Enqueue(Wait, new WaitInput(60_000));
        foreach (var id in manual)
        {
            await host.WaitForRunAsync(id, JobRunState.Succeeded, Slow);
        }

        await host.WaitForRunAsync(failed, JobRunState.Failed, Slow);
        await host.WaitForRunAsync(waiting, JobRunState.Running, Slow);

        // A delayed run whose time has passed but that no worker took yet: shown (and filtered) as Queued.
        var now = DateTime.UtcNow;
        await host.WithDbAsync(async db =>
        {
            var change = new JobStateChange("due-1", Work, JobTrigger.Scheduled, Guid.NewGuid(), "{}", null, now.AddMinutes(-2), JobRunState.Scheduled, now.AddMinutes(-2), "test", ScheduledForUtc: now.AddSeconds(-30));
            var run = JobRun.Create(change);
            run.Apply(change, now.AddMinutes(-2));
            db.Add(run);
            return await db.SaveChangesAsync();
        });

        // Newest first, paged.
        var all = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?pageSize=100", Viewer);
        Assert.Equal(9, all.TotalCount);
        Assert.Equal(all.Items.OrderByDescending(r => r.CreatedAtUtc).Select(r => r.RunId), all.Items.Select(r => r.RunId));
        var page1 = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?page=1&pageSize=4", Viewer);
        var page3 = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?page=3&pageSize=4", Viewer);
        Assert.Equal((9, 1, 4, 4), (page1.TotalCount, page1.Page, page1.PageSize, page1.Items.Count));
        Assert.Equal(all.Items.Take(4).Select(r => r.RunId), page1.Items.Select(r => r.RunId));
        Assert.Equal(all.Items.Skip(8).Select(r => r.RunId), page3.Items.Select(r => r.RunId));
        Assert.Empty((await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?page=4&pageSize=4", Viewer)).Items);
        Assert.Equal(20, (await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs", Viewer)).PageSize);

        // Filters.
        Assert.Equal(1, (await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?definitionId={Wait}", Viewer)).TotalCount);
        var finished = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?state=Succeeded&state=Failed", Viewer);
        Assert.Equal(manual.Append(failed).Order(StringComparer.Ordinal), finished.Items.Select(r => r.RunId).Order(StringComparer.Ordinal));
        var queued = Assert.Single((await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?state=Queued", Viewer)).Items);
        Assert.Equal(("due-1", JobRunState.Queued), (queued.RunId, queued.State));
        var scheduledRuns = Assert.Single((await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?state=Scheduled", Viewer)).Items);
        Assert.Equal(later, scheduledRuns.RunId);
        var scheduledTrigger = await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?trigger=Scheduled&state=Scheduled&state=Queued&definitionId={Work}", Viewer);
        Assert.Equal(new[] { "due-1", later }.Order(StringComparer.Ordinal), scheduledTrigger.Items.Select(r => r.RunId).Order(StringComparer.Ordinal));
        Assert.Equal(7, (await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?trigger=Manual", Viewer)).TotalCount);
        Assert.Equal(8, (await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?fromUtc={Uri.EscapeDataString(start.ToString("O"))}", Viewer)).TotalCount);
        Assert.Equal(1, (await GetAsync<PagedResult<JobRunDto>>(host, $"{Base}/runs?toUtc={Uri.EscapeDataString(start.ToString("O"))}", Viewer)).TotalCount);
        Assert.Equal(JobRunState.Queued, (await GetAsync<JobRunDetailsDto>(host, $"{Base}/runs/due-1", Viewer)).State);

        // Bad queries: 400 problem details.
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, $"{Base}/runs?pageSize=101", Viewer), HttpStatusCode.BadRequest, JobErrorCodes.RunList.PageSize.OutOfRange.Code);
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, $"{Base}/runs?page=0", Viewer), HttpStatusCode.BadRequest, JobErrorCodes.RunList.Page.Invalid.Code);
        await AssertProblemAsync(await SendAsync(host, HttpMethod.Get, $"{Base}/runs?fromUtc=2026-12-10T00:00:00Z&toUtc=2026-12-09T00:00:00Z", Viewer), HttpStatusCode.BadRequest, JobErrorCodes.RunList.Range.Invalid.Code);
        var badState = await SendAsync(host, HttpMethod.Get, $"{Base}/runs?state=Sleeping", Viewer);
        Assert.Equal(HttpStatusCode.BadRequest, badState.StatusCode);
        Assert.Equal("application/problem+json", badState.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(host, HttpMethod.Get, $"{Base}/runs?state=42", Viewer)).StatusCode);

        // The summary.
        var summary = await GetAsync<JobsSummaryDto>(host, $"{Base}/summary", Viewer);
        Assert.Equal(("test", 1, 1, 1, 1, 5, 1, 1), (summary.Service, summary.Running, summary.Queued, summary.Scheduled, summary.Failed, summary.SucceededLast24Hours, summary.FailedLast24Hours, summary.Servers));
        Assert.True(Math.Abs((summary.ObservedAtUtc - DateTime.UtcNow).TotalMinutes) < 1);

        scheduler.Cancel(waiting);
    }

    private static async Task<JobsApiTestHost> CreateAsync(ITestOutputHelper? output = null)
    {
        var host = await JobsApiTestHost.CreateAsync(jobs =>
        {
            jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work));
            jobs.Add<WaitJob, WaitInput>(TestDefinitions.Wait(Wait));
            jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Recurring) with { Kind = JobKind.Recurring, Cron = "0 0 1 1 *" });
            jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(ScheduleOnly) with { Kind = JobKind.Recurring, Cron = "0 0 1 1 *", ManualRun = false });
        }, output);
        host.Grant(Viewer, JobsApiTestHost.ViewPermission);
        host.Grant(Operator, JobsApiTestHost.ManagePermission);
        return host;
    }

    private Task<JobsApiTestHost> CreateAsync() => CreateAsync(output);

    private static string Key() => Guid.NewGuid().ToString();

    private static async Task<HttpResponseMessage> SendAsync(JobsApiTestHost host, HttpMethod method, string url, Guid? user, object? body = null, string? key = null)
    {
        using var request = JobsApiTestHost.Request(method, url, user, body is null ? null : JsonContent.Create(body, options: Json), key);
        return await host.Client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostAsync(JobsApiTestHost host, string url) => SendAsync(host, HttpMethod.Post, url, Operator, new { }, Key());

    private static async Task<T> GetAsync<T>(JobsApiTestHost host, string url, Guid user)
    {
        var response = await SendAsync(host, HttpMethod.Get, url, user);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private static async Task<JobRunAcceptedDto> StartAsync(JobsApiTestHost host, string definitionId, object input, DateTimeOffset? runAtUtc = null)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{definitionId}/runs", Operator, new { input, runAtUtc }, Key());
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"Run {definitionId}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!;
    }

    private static async Task AssertFieldErrorAsync(JobsApiTestHost host, object body, string field, string message)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{Work}/runs", Operator, body, Key());
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json))!;
        Assert.True(problem.Errors.TryGetValue(field, out var messages), $"No error for {field}: {string.Join(", ", problem.Errors.Keys)}");
        Assert.Contains(messages, m => m.Contains(message, StringComparison.Ordinal));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(code, body, StringComparison.Ordinal);
    }

    private static IReadOnlyCollection<string> RecurringIds(JobsApiTestHost host)
    {
        using var connection = host.Services.GetRequiredService<JobStorage>().GetConnection();
        return connection.GetAllItemsFromSet("recurring-jobs");
    }

    private static Task WaitRegisteredAsync(JobsApiTestHost host, string id) =>
        Eventually.WaitAsync(() => RecurringIds(host).Contains(id), Slow, () => $"{id} to be registered");

    private static async Task<List<AuditView>> AuditAsync(JobsApiTestHost host) =>
        [.. (await host.AuditPayloadsAsync()).Select(AuditView.Parse)];

    [GeneratedRegex("^[0-9A-Z]{4}-[0-9A-Z]{4}$")]
    private static partial Regex ErrorIdPattern();

    /// <summary>An <c>AuditEntryRecorded</c> as the outbox holds it.</summary>
    private sealed record AuditView(string EntityType, string EntityId, string? EntityLabel, string Operation, string ActorType, Guid? ActorId, IReadOnlyList<(string Property, string? OldValue, string? NewValue)> Changes)
    {
        public IReadOnlyDictionary<string, string?> Facts => Changes.Where(c => c.OldValue is null).ToDictionary(c => c.Property, c => c.NewValue);

        public (string?, string?) StateChange => Changes.Single(c => c.Property == "State") is var s ? (s.OldValue, s.NewValue) : default;

        public static AuditView Parse(string payload)
        {
            var root = JsonDocument.Parse(payload).RootElement;
            var actor = root.GetProperty("actor");
            return new AuditView(
                root.GetProperty("entityType").GetString()!,
                root.GetProperty("entityId").GetString()!,
                root.GetProperty("entityLabel").GetString(),
                root.GetProperty("operation").GetString()!,
                actor.GetProperty("type").GetString()!,
                actor.GetProperty("userId").ValueKind == JsonValueKind.Null ? null : actor.GetProperty("userId").GetGuid(),
                [.. root.GetProperty("changes").EnumerateArray().Select(c => (c.GetProperty("property").GetString()!, c.GetProperty("oldValue").GetString(), c.GetProperty("newValue").GetString()))]);
        }
    }
}
