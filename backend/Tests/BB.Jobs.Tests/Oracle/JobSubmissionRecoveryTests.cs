using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Application.Idempotency;
using BB.Domain.Errors;
using BB.Infrastructure.Idempotency;
using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Jobs.Tests.Support;
using BB.Web.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace BB.Jobs.Tests.Oracle;

/// <summary>
/// PR 9 review findings 2 and 8 (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11), on Oracle with the real Hangfire server: an
/// operator action whose request stops half way (the pod dies after Hangfire took the job, or before; the audit write
/// fails) ends with one run, one tracking id, one business effect and exactly one audit entry, whether its replay or the
/// reconciler finishes it.
/// <para>
/// A crash is simulated by a hook that throws at the boundary, with the HTTP idempotency claim kept (a dead pod never
/// releases it, <see cref="ClaimKeepingStore"/>) and a 2 s claim timeout, so the replay runs only after the claim expired.
/// </para>
/// </summary>
public sealed class JobSubmissionRecoveryTests(ITestOutputHelper output)
{
    private const string Work = "test.recovery.work";
    private const string Base = "/jobs/test";
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid Operator = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [OracleFact]
    public async Task A_start_interrupted_after_Hangfire_accepted_it_is_found_on_replay_with_one_run_and_one_effect()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobSubmissionHooks>();
        var key = Guid.NewGuid().ToString();
        var body = new { input = new { items = 2 } };

        // The pod "dies" after Hangfire committed the job, before the submission and the HTTP response were recorded.
        string? dispatchedRunId = null;
        hooks.AfterDispatch = (_, runId) =>
        {
            dispatchedRunId = runId;
            hooks.AfterDispatch = null;
            throw new SimulatedCrashException();
        };
        var lost = await StartAsync(host, body, key);
        Assert.Equal(HttpStatusCode.InternalServerError, lost.StatusCode);
        Assert.NotNull(dispatchedRunId);
        var pending = await SubmissionAsync(host);
        Assert.Equal(JobSubmissionState.Pending, pending.State);

        // A replay while the dead request's claim is still held: in progress, with a stable code and a delay.
        var early = await StartAsync(host, body, key);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal([PlatformErrorCodes.Idempotency.InProgress.Code], await CodesAsync(early));
        Assert.NotNull(early.Headers.RetryAfter);

        // After the claim expired, the replay finds the run Hangfire already has: same run id, nothing dispatched again.
        await Task.Delay(ClaimTimeout + TimeSpan.FromMilliseconds(500));
        var replay = await StartAsync(host, body, key);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        var accepted = (await replay.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!;
        Assert.Equal(dispatchedRunId, accepted.RunId);

        var run = await host.WaitForRunAsync(accepted.RunId, JobRunState.Succeeded, Slow);
        var submission = await SubmissionAsync(host);
        Assert.Equal((JobSubmissionState.Accepted, accepted.RunId, pending.OperationId), (submission.State, submission.RunId, submission.OperationId));
        Assert.Equal(submission.OperationId, run.OperationId);
        await AssertOneRunAndOneEffectAsync(host, accepted.RunId);

        // The HTTP store answers further replays; once it forgot the key (24 h), the submission still does.
        var again = await StartAsync(host, body, key);
        Assert.Equal("true", again.Headers.GetValues(IdempotencyEndpointExtensions.ReplayedHeaderName).Single());
        await host.WithDbAsync(db => db.Set<IdempotencyRecord>().ExecuteDeleteAsync());
        var afterForget = await StartAsync(host, body, key);
        Assert.Equal(HttpStatusCode.Accepted, afterForget.StatusCode);
        Assert.Equal(accepted.RunId, (await afterForget.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId);
        Assert.False(afterForget.Headers.Contains(IdempotencyEndpointExtensions.ReplayedHeaderName));

        // The same key with another body is still refused, by the HTTP store and by the submission alike.
        var reused = await StartAsync(host, new { input = new { items = 3 } }, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        await host.WithDbAsync(db => db.Set<IdempotencyRecord>().ExecuteDeleteAsync());
        var reusedLater = await StartAsync(host, new { input = new { items = 3 } }, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reusedLater.StatusCode);
        Assert.Equal([PlatformErrorCodes.Idempotency.KeyReused.Code], await CodesAsync(reusedLater));
        await AssertOneRunAndOneEffectAsync(host, accepted.RunId);

        // One audit entry for the action, under the submission's id.
        var audit = Assert.Single(await AuditAsync(host));
        Assert.Equal((submission.Id, accepted.RunId, "RunNow", "Accepted"), (audit.EntryId, audit.EntityId, audit.Facts["Action"], audit.Facts["Outcome"]));
    }

    [OracleFact]
    public async Task A_start_interrupted_before_Hangfire_saw_it_is_dispatched_once_by_the_reconciler_and_its_replay_gets_that_run()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobSubmissionHooks>();
        var key = Guid.NewGuid().ToString();
        var body = new { input = new { items = 1 } };

        hooks.BeforeDispatch = _ =>
        {
            hooks.BeforeDispatch = null;
            throw new SimulatedCrashException();
        };
        Assert.Equal(HttpStatusCode.InternalServerError, (await StartAsync(host, body, key)).StatusCode);
        Assert.Empty(await host.WithDbAsync(db => db.Set<JobRun>().ToListAsync()));
        Assert.Empty(await AuditAsync(host));

        // No replay: the reconciler carries the recorded action out, once.
        var reconciler = host.Services.GetRequiredService<JobSubmissionReconciler>();
        Assert.Equal(1, await reconciler.ReconcileAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None));
        Assert.Equal(0, await reconciler.ReconcileAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None));
        var submission = await SubmissionAsync(host);
        Assert.Equal(JobSubmissionState.Accepted, submission.State);
        await host.WaitForRunAsync(submission.RunId!, JobRunState.Succeeded, Slow);

        // The operator's replay, after the claim expired, gets that run.
        await Task.Delay(ClaimTimeout + TimeSpan.FromMilliseconds(500));
        var replay = await StartAsync(host, body, key);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(submission.RunId, (await replay.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId);
        await AssertOneRunAndOneEffectAsync(host, submission.RunId!);

        // Audited once, as the operator (not the reconciler), with the request's correlation id.
        var audit = Assert.Single(await AuditAsync(host));
        Assert.Equal((submission.Id, "User", (Guid?)Operator, submission.TraceId), (audit.EntryId, audit.ActorType, audit.ActorId, audit.CorrelationId));
        Assert.Equal(("RunNow", "Accepted", submission.Id.ToString()), (audit.Facts["Action"], audit.Facts["Outcome"], audit.Facts["Submission"]));
    }

    [OracleFact]
    public async Task A_retry_interrupted_after_Hangfire_accepted_it_is_not_retried_again_on_replay()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobSubmissionHooks>();

        var start = await StartAsync(host, new { input = new { items = 1, failTimes = 1 } }, Guid.NewGuid().ToString());
        var runId = (await start.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId;
        await host.WaitForRunAsync(runId, JobRunState.Failed, Slow);

        var key = Guid.NewGuid().ToString();
        hooks.AfterDispatch = (_, _) =>
        {
            hooks.AfterDispatch = null;
            throw new SimulatedCrashException();
        };
        Assert.Equal(HttpStatusCode.InternalServerError, (await RetryAsync(host, runId, key)).StatusCode);
        var retried = await host.WaitForRunAsync(runId, JobRunState.Succeeded, Slow);
        Assert.Equal(2, retried.Attempt);

        // The run is Succeeded now: without the submission this replay would be a 409 (or, had it failed again, a
        // second retry). It is the retry that was accepted.
        await Task.Delay(ClaimTimeout + TimeSpan.FromMilliseconds(500));
        var replay = await RetryAsync(host, runId, key);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(runId, (await replay.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId);

        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Equal(2, (await host.RunAsync(runId))!.Attempt);
        Assert.Equal(2, host.Recorder.Started.Count(s => s.RunId == runId));
        var retries = (await AuditAsync(host)).Where(a => a.Facts["Action"] == "Retry").ToList();
        var retryAudit = Assert.Single(retries);
        Assert.Equal(("Accepted", "Failed", "Queued"), (retryAudit.Facts["Outcome"], retryAudit.StateChange.OldValue, retryAudit.StateChange.NewValue));
    }

    [OracleFact]
    public async Task An_audit_write_that_fails_after_an_accepted_action_is_completed_once_by_the_reconciler_without_reapplying_it()
    {
        await using var host = await CreateAsync();
        var hooks = host.Services.GetRequiredService<JobSubmissionHooks>();

        // The audit write (the submission's completion) breaks after Hangfire accepted the run: the operator still gets
        // the 202 with the run, and the submission stays pending with the actor, action and target already recorded.
        hooks.BeforeComplete = _ => throw new InvalidOperationException("The audit outbox is unavailable.");
        var response = await StartAsync(host, new { input = new { items = 1 } }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var runId = (await response.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!.RunId;
        await host.WaitForRunAsync(runId, JobRunState.Succeeded, Slow);
        Assert.Empty(await AuditAsync(host));
        var pending = await SubmissionAsync(host);
        Assert.Equal((JobSubmissionState.Pending, Operator.ToString(), JobSubmissionAction.StartRun, Work), (pending.State, pending.Caller, pending.Action, pending.Target));

        // A round while it is still broken changes nothing; once restored, one round completes it, and later rounds
        // find nothing to do.
        var reconciler = host.Services.GetRequiredService<JobSubmissionReconciler>();
        await reconciler.ReconcileAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None);
        Assert.Empty(await AuditAsync(host));
        hooks.BeforeComplete = null;
        Assert.Equal(1, await reconciler.ReconcileAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None));
        Assert.Equal(0, await reconciler.ReconcileAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None));

        var submission = await SubmissionAsync(host);
        Assert.Equal((JobSubmissionState.Accepted, runId), (submission.State, submission.RunId));
        var audit = Assert.Single(await AuditAsync(host));
        Assert.Equal((submission.Id, "JobRun", runId, "User", (Guid?)Operator), (audit.EntryId, audit.EntityType, audit.EntityId, audit.ActorType, audit.ActorId));
        Assert.Equal(("RunNow", "Accepted", Work), (audit.Facts["Action"], audit.Facts["Outcome"], audit.Facts["Definition"]));
        Assert.Equal(submission.TraceId, audit.CorrelationId);

        // The business action was not applied again.
        await AssertOneRunAndOneEffectAsync(host, runId);
    }

    private async Task<JobsApiTestHost> CreateAsync()
    {
        var host = await JobsApiTestHost.CreateAsync(
            jobs => jobs.Add<WorkJob, WorkInput>(TestDefinitions.Work(Work)),
            output,
            new Dictionary<string, string?>
            {
                ["Idempotency:InProgressTimeout"] = ClaimTimeout.ToString(),
                // The tests drive the reconciler themselves.
                ["Jobs:Submissions:ReconcileInterval"] = "01:00:00",
            },
            services =>
            {
                services.AddSingleton<EfIdempotencyStore<TestJobsDbContext>>();
                services.AddSingleton<IIdempotencyStore>(sp => new ClaimKeepingStore(sp.GetRequiredService<EfIdempotencyStore<TestJobsDbContext>>()));
            });
        host.Grant(Operator, JobsApiTestHost.ManagePermission);
        return host;
    }

    private static async Task AssertOneRunAndOneEffectAsync(JobsApiTestHost host, string runId)
    {
        await Task.Delay(TimeSpan.FromSeconds(1));
        var run = Assert.Single(await host.WithDbAsync(db => db.Set<JobRun>().AsNoTracking().ToListAsync()));
        Assert.Equal((runId, 1), (run.RunId, run.Attempt));
        var effect = Assert.Single(host.Recorder.Finished);
        Assert.Equal((runId, run.OperationId), (effect.RunId, effect.OperationId));
        Assert.Single(host.Recorder.Started);
    }

    private static Task<JobSubmission> SubmissionAsync(JobsApiTestHost host) =>
        host.WithDbAsync(db => db.Set<JobSubmission>().AsNoTracking().SingleAsync());

    private static async Task<HttpResponseMessage> StartAsync(JobsApiTestHost host, object body, string key)
    {
        using var request = JobsApiTestHost.Request(HttpMethod.Post, $"{Base}/definitions/{Work}/runs", Operator, JsonContent.Create(body, options: Json), key);
        return await host.Client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> RetryAsync(JobsApiTestHost host, string runId, string key)
    {
        using var request = JobsApiTestHost.Request(HttpMethod.Post, $"{Base}/runs/{runId}/retry", Operator, JsonContent.Create(new { }, options: Json), key);
        return await host.Client.SendAsync(request);
    }

    private static async Task<string[]> CodesAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. document.RootElement.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!)];
    }

    private static async Task<List<AuditEntry>> AuditAsync(JobsApiTestHost host) =>
        [.. (await host.AuditPayloadsAsync()).Select(AuditEntry.Parse)];

    /// <summary>The process "dies" here.</summary>
    private sealed class SimulatedCrashException() : Exception("Simulated crash of the worker.");

    /// <summary>
    /// The HTTP idempotency store as a crashed pod leaves it: a claim is never released (its request died), so it is
    /// taken again only after <c>Idempotency:InProgressTimeout</c>.
    /// </summary>
    private sealed class ClaimKeepingStore(IIdempotencyStore inner) : IIdempotencyStore
    {
        public Task<IdempotencyClaim> ClaimAsync(string keyHash, string fingerprint, CancellationToken cancellationToken) =>
            inner.ClaimAsync(keyHash, fingerprint, cancellationToken);

        public Task CompleteAsync(string keyHash, IdempotentResponse response, CancellationToken cancellationToken) =>
            inner.CompleteAsync(keyHash, response, cancellationToken);

        public Task ReleaseAsync(string keyHash, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>An <c>AuditEntryRecorded</c> as the outbox holds it.</summary>
    private sealed record AuditEntry(
        Guid EntryId,
        string EntityType,
        string EntityId,
        string ActorType,
        Guid? ActorId,
        string? CorrelationId,
        IReadOnlyList<(string Property, string? OldValue, string? NewValue)> Changes)
    {
        public IReadOnlyDictionary<string, string?> Facts => Changes.Where(c => c.OldValue is null).ToDictionary(c => c.Property, c => c.NewValue);

        public (string? OldValue, string? NewValue) StateChange => Changes.Single(c => c.Property == "State") is var s ? (s.OldValue, s.NewValue) : default;

        public static AuditEntry Parse(string payload)
        {
            var root = JsonDocument.Parse(payload).RootElement;
            var actor = root.GetProperty("actor");
            return new AuditEntry(
                root.GetProperty("entryId").GetGuid(),
                root.GetProperty("entityType").GetString()!,
                root.GetProperty("entityId").GetString()!,
                actor.GetProperty("type").GetString()!,
                actor.GetProperty("userId").ValueKind == JsonValueKind.Null ? null : actor.GetProperty("userId").GetGuid(),
                root.GetProperty("correlationId").ValueKind == JsonValueKind.Null ? null : root.GetProperty("correlationId").GetString(),
                [.. root.GetProperty("changes").EnumerateArray().Select(c => (c.GetProperty("property").GetString()!, c.GetProperty("oldValue").GetString(), c.GetProperty("newValue").GetString()))]);
        }
    }
}
