using System.ComponentModel;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Audit.Contracts.Events;
using BB.Application.Idempotency;
using BB.Application.Paging;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Scheduling;
using BB.Observability;
using BB.Observability.Errors;
using BB.Web;
using BB.Web.Idempotency;
using Hangfire;
using Hangfire.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Audit.Client.Recording;
using Platform.Authorization.Client.Enforcement;

namespace BB.Jobs.Management;

/// <summary>
/// The job management API of a worker (docs/plans/BACKGROUND-JOBS-PLAN.md §8, §11): every route under
/// <c>/jobs/{service}</c>, so Web.Bff forwards <c>/api/jobs/&lt;service&gt;/...</c> unchanged and one OpenAPI document
/// (and one generated client) fits every worker. Hangfire never shows: the API speaks in definitions, runs and states.
/// </summary>
public static partial class JobManagementEndpoints
{
    /// <summary>Tag of the operations in the OpenAPI document.</summary>
    public const string Tag = "Jobs";

    /// <summary>Largest page of the runs list.</summary>
    public const int MaxPageSize = 100;

    public const int DefaultPageSize = 20;

    /// <summary>How far ahead a run may be scheduled.</summary>
    public static readonly TimeSpan MaxRunAhead = TimeSpan.FromDays(366);

    /// <summary>How far in the past a <c>runAtUtc</c> may be (clock skew); it then runs at once.</summary>
    public static readonly TimeSpan RunAtTolerance = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Maps the management API. GETs need <paramref name="viewPermission"/> or <paramref name="managePermission"/>, POSTs
    /// <paramref name="managePermission"/>; every POST needs an <c>Idempotency-Key</c>; operator actions are audited.
    /// Needs <c>AddPlatformJobs</c>, authentication, <c>AddPlatformAuthorization</c> (enforcement), an idempotency store
    /// and <c>AddPlatformAudit</c> on the same DbContext; it throws at start when one is missing.
    /// </summary>
    /// <param name="serviceName">The worker's service (<c>sales</c>): a request for another <c>{service}</c> gets 404.</param>
    public static RouteGroupBuilder MapJobManagementEndpoints(this IEndpointRouteBuilder app, string serviceName, string viewPermission, string managePermission)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewPermission);
        ArgumentException.ThrowIfNullOrWhiteSpace(managePermission);
        CheckServices(app.ServiceProvider, serviceName);

        var api = new JobManagementApi(serviceName, managePermission);
        var group = app.MapGroup("/jobs/{service}").WithTags(Tag);
        group.AddEndpointFilter(api.OwnServiceOnly);
        group.WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status404NotFound, typeof(ProblemDetails), ["application/problem+json"]));

        group.MapGet("/summary", api.GetSummary)
            .WithName("GetJobsSummary")
            .WithSummary("Counts of the service's runs")
            .WithDescription("Running, queued (including scheduled runs whose time has come), scheduled, failed now (not retried), "
                + "succeeded and failed in the last 24 hours, and the live job servers. Web.Bff's overview reads it from every worker.")
            .RequirePermission(viewPermission, managePermission);

        group.MapGet("/definitions", api.ListDefinitions)
            .WithName("ListJobDefinitions")
            .WithSummary("List job definitions")
            .WithDescription("Every definition with its schedule, pause flag, next and last run, input fields (for the run form) and "
                + "the actions the caller may take.")
            .RequirePermission(viewPermission, managePermission);

        group.MapGet("/definitions/{id}", api.GetDefinition)
            .WithName("GetJobDefinition")
            .WithSummary("Get a job definition")
            .RequirePermission(viewPermission, managePermission);

        group.MapPost("/definitions/{id}/runs", api.StartRun)
            .WithIdempotency(required: true)
            .WithName("StartJobRun")
            .WithSummary("Run a job now or at a time")
            .WithDescription("Validates `input` against the definition's input fields (errors keyed `input.<field>`). Without `runAtUtc` "
                + "the run is queued now; with it, the run waits until then (at most a year ahead). 202 with the run id and its status "
                + "URL. 409: the definition cannot be run by hand. The same Idempotency-Key returns the same run, also after a lost "
                + "response or a worker restart (the action is recorded before it is dispatched, and dispatched once).")
            .Produces<JobRunAcceptedDto>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(managePermission);

        group.MapPost("/definitions/{id}/pause", api.Pause)
            .WithIdempotency(required: true)
            .WithName("PauseJobDefinition")
            .WithSummary("Pause a recurring job")
            .WithDescription("Stops its schedule on every worker pod until resumed (kept across restarts). Runs already queued and manual "
                + "runs are not affected. 409: the definition is not recurring.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(managePermission);

        group.MapPost("/definitions/{id}/resume", api.Resume)
            .WithIdempotency(required: true)
            .WithName("ResumeJobDefinition")
            .WithSummary("Resume a paused recurring job")
            .WithDescription("Schedules it again from its next occurrence. 409: the definition is not recurring.")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(managePermission);

        group.MapGet("/runs", api.ListRuns)
            .WithName("ListJobRuns")
            .WithSummary("List runs")
            .WithDescription("Newest first. Filters: `definitionId`, `state` (repeat it for several), `trigger`, and the creation time "
                + "range `fromUtc` (inclusive) to `toUtc` (exclusive). `page` from 1, `pageSize` 1-100 (default 20).")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(viewPermission, managePermission);

        group.MapGet("/runs/{runId}", api.GetRun)
            .WithName("GetJobRun")
            .WithSummary("Get a run with its history")
            .WithDescription("The run, its progress, its events and attempts, the error id, safe message and trace id of the latest "
                + "failure (never a stack trace: the details are in the logs under the error id), and the caller's actions.")
            .RequirePermission(viewPermission, managePermission);

        group.MapPost("/runs/{runId}/retry", api.Retry)
            .WithIdempotency(required: true)
            .WithName("RetryJobRun")
            .WithSummary("Retry a failed or cancelled run")
            .WithDescription("Queues the run again with the same run id and operation id. 409: the run is not Failed or Cancelled "
                + "(or the job engine no longer has it).")
            .Produces<JobRunAcceptedDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(managePermission);

        group.MapPost("/runs/{runId}/cancel", api.Cancel)
            .WithIdempotency(required: true)
            .WithName("CancelJobRun")
            .WithSummary("Cancel a scheduled, queued or running run")
            .WithDescription("A running job gets its cancellation token cancelled and stops at its next check. 409: the run is not "
                + "Scheduled, Queued or Running.")
            .Produces<JobRunAcceptedDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(managePermission);

        return group;
    }

    /// <summary>Fails at start, not at the first request, when the worker misses a part the API needs.</summary>
    private static void CheckServices(IServiceProvider services, string serviceName)
    {
        var isService = services.GetRequiredService<IServiceProviderIsService>();
        var missing = new List<string>();
        if (!isService.IsService(typeof(JobDefinitionRegistry)) || !isService.IsService(typeof(IJobManagementStore)))
        {
            missing.Add("AddPlatformJobs<TDbContext>(...)");
        }

        if (!isService.IsService(typeof(IPermissionChecker)))
        {
            missing.Add("AddPlatformAuthorization(...) (permission enforcement)");
        }

        if (!isService.IsService(typeof(IIdempotencyStore)))
        {
            missing.Add("AddIdempotencyStore<TDbContext>(...)");
        }

        if (!isService.IsService(typeof(AuditRecorder)))
        {
            missing.Add("AddPlatformAudit(...)");
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException("The job management API needs " + string.Join(", ", missing) + ".");
        }

        var registry = services.GetRequiredService<JobDefinitionRegistry>();
        if (!string.Equals(registry.ServiceName, serviceName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"MapJobManagementEndpoints(\"{serviceName}\") does not match AddPlatformJobs(\"{registry.ServiceName}\").");
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Job {Action} of {DefinitionId} accepted for user {UserId}: run {RunId}")]
    private static partial void Accepted(ILogger logger, string action, string definitionId, string? userId, string? runId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Job {Action} of {DefinitionId} rejected for user {UserId}: {Reason}")]
    private static partial void Rejected(ILogger logger, string action, string definitionId, string? userId, string reason);

    /// <summary>The handlers, bound to one worker's service and permission.</summary>
    private sealed class JobManagementApi(string serviceName, string managePermission)
    {
        private const string RunEntity = "JobRun";
        private const string DefinitionEntity = "JobDefinition";
        private const string ScheduleEntity = "JobSchedule";

        public async ValueTask<object?> OwnServiceOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
        {
            var requested = context.HttpContext.GetRouteValue("service") as string;
            if (!string.Equals(requested, serviceName, StringComparison.Ordinal))
            {
                return Problem(StatusCodes.Status404NotFound, "Not found", $"This worker runs the jobs of '{serviceName}' only.", "jobs.service.not-found");
            }

            return await next(context);
        }

        public async Task<Ok<JobsSummaryDto>> GetSummary(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            IJobManagementStore store,
            JobStorage storage,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            var now = time.GetUtcNow().UtcDateTime;
            var counts = await store.CountAsync(now, cancellationToken);
            var servers = storage.GetMonitoringApi().Servers().Count;
            return TypedResults.Ok(new JobsSummaryDto(
                serviceName, counts.Running, counts.Queued, counts.Scheduled, counts.Failed, counts.SucceededLast24Hours, counts.FailedLast24Hours, servers, now));
        }

        public async Task<Ok<IReadOnlyList<JobDefinitionDto>>> ListDefinitions(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            JobStorage storage,
            IPermissionChecker permissions,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            var definitions = registry.Definitions.OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            var dtos = await DescribeAsync(definitions, http.User, registry, store, storage, permissions, time.GetUtcNow().UtcDateTime, cancellationToken);
            return TypedResults.Ok(dtos);
        }

        public async Task<Results<Ok<JobDefinitionDto>, ProblemHttpResult>> GetDefinition(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Definition id, e.g. `sales.messaging.purge`.")] string id,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            JobStorage storage,
            IPermissionChecker permissions,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            if (!registry.TryGet(id, out var definition))
            {
                return DefinitionNotFound(id);
            }

            var dtos = await DescribeAsync([definition], http.User, registry, store, storage, permissions, time.GetUtcNow().UtcDateTime, cancellationToken);
            return TypedResults.Ok(dtos[0]);
        }

        public async Task<Results<Accepted<JobRunAcceptedDto>, ProblemHttpResult>> StartRun(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Definition id, e.g. `sales.messaging.purge`.")] string id,
            StartJobRunRequest request,
            HttpContext http,
            JobDefinitionRegistry registry,
            JobSubmissionProcessor processor,
            IJobManagementStore store,
            TimeProvider time,
            ILogger<JobManagementApi> logger,
            CancellationToken cancellationToken)
        {
            if (!registry.TryGetRegistration(id, out var registration))
            {
                return DefinitionNotFound(id);
            }

            var action = request.RunAtUtc is null ? "RunNow" : "RunAt";
            var definition = registration.Definition;
            var userId = UserId(http.User);
            if (!definition.ManualRun)
            {
                const string reason = "This job cannot be run by hand; it runs on its schedule only.";
                await RejectAsync(store, logger, action, DefinitionEntity, id, id, definition.Name, userId, reason, cancellationToken);
                return Problem(StatusCodes.Status409Conflict, "Conflict", reason, "jobs.definition.manual-run-disabled");
            }

            var (input, errors) = JobInputSchema.Read(registration.InputType, request.Input);
            var now = time.GetUtcNow();
            if (request.RunAtUtc is { } runAt)
            {
                if (runAt < now - RunAtTolerance)
                {
                    errors["runAtUtc"] = ["The time must not be in the past."];
                }
                else if (runAt > now + MaxRunAhead)
                {
                    errors["runAtUtc"] = ["The time must be at most a year ahead."];
                }
            }

            if (errors.Count > 0)
            {
                await RejectAsync(store, logger, action, DefinitionEntity, id, id, definition.Name, userId,
                    "Invalid request: " + string.Join(" ", errors.Select(e => $"{e.Key}: {string.Join(" ", e.Value)}")), cancellationToken);
                return ValidationProblem(errors, "jobs.input.invalid");
            }

            var outcome = await processor.SubmitAsync(
                Submission(http, JobSubmissionAction.StartRun, id, id, userId, JobSubmissionProcessor.SerializeStart(request)), cancellationToken);
            return ToResult(http, outcome);
        }

        public Task<Results<NoContent, ProblemHttpResult>> Pause(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Definition id, e.g. `sales.messaging.purge`.")] string id,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            RecurringJobRegistrar recurringJobs,
            TimeProvider time,
            ILogger<JobManagementApi> logger,
            CancellationToken cancellationToken) =>
            SetPausedAsync(id, paused: true, http, registry, store, recurringJobs, time, logger, cancellationToken);

        public Task<Results<NoContent, ProblemHttpResult>> Resume(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Definition id, e.g. `sales.messaging.purge`.")] string id,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            RecurringJobRegistrar recurringJobs,
            TimeProvider time,
            ILogger<JobManagementApi> logger,
            CancellationToken cancellationToken) =>
            SetPausedAsync(id, paused: false, http, registry, store, recurringJobs, time, logger, cancellationToken);

        public async Task<Results<Ok<PagedResult<JobRunDto>>, ProblemHttpResult>> ListRuns(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Page number, from 1. Default 1.")] int? page,
            [Description("Runs per page, 1-100. Default 20.")] int? pageSize,
            [Description("Only runs of this definition.")] string? definitionId,
            [Description("Only runs in these states (repeat the parameter for several).")] JobRunState[]? state,
            [Description("Only runs with this trigger.")] JobTrigger? trigger,
            [Description("Only runs created at or after this time.")] DateTimeOffset? fromUtc,
            [Description("Only runs created before this time.")] DateTimeOffset? toUtc,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (page is < 1)
            {
                errors["page"] = ["The page starts at 1."];
            }

            if (pageSize is < 1 or > MaxPageSize)
            {
                errors["pageSize"] = [$"The page size must be between 1 and {MaxPageSize}."];
            }

            var states = state ?? [];
            if (states.Any(s => !Enum.IsDefined(s)))
            {
                errors["state"] = ["Unknown state."];
            }

            if (trigger is { } t && !Enum.IsDefined(t))
            {
                errors["trigger"] = ["Unknown trigger."];
            }

            if (fromUtc is { } from && toUtc is { } to && from >= to)
            {
                errors["toUtc"] = ["toUtc must be later than fromUtc."];
            }

            if (errors.Count > 0)
            {
                return ValidationProblem(errors, "jobs.runs.invalid-query");
            }

            var now = time.GetUtcNow().UtcDateTime;
            var query = new JobRunQuery(
                page ?? 1, pageSize ?? DefaultPageSize, string.IsNullOrWhiteSpace(definitionId) ? null : definitionId,
                states, trigger, fromUtc?.UtcDateTime, toUtc?.UtcDateTime);
            var result = await store.ListRunsAsync(query, now, cancellationToken);
            return TypedResults.Ok(new PagedResult<JobRunDto>([.. result.Items.Select(r => ToDto(r, registry, now))], result.TotalCount, result.Page, result.PageSize));
        }

        public async Task<Results<Ok<JobRunDetailsDto>, ProblemHttpResult>> GetRun(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Run id.")] string runId,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            IPermissionChecker permissions,
            TimeProvider time,
            CancellationToken cancellationToken)
        {
            var run = await store.FindRunAsync(runId, cancellationToken);
            if (run is null)
            {
                return RunNotFound(runId);
            }

            var events = await store.EventsAsync(runId, cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            var state = JobRunStates.Effective(run, now);
            var canManage = permissions.HasAny(http.User, [managePermission]);
            registry.TryGet(run.DefinitionId, out var definition);
            return TypedResults.Ok(new JobRunDetailsDto(
                run.RunId,
                run.DefinitionId,
                definition?.Name ?? run.DefinitionId,
                definition?.NameAr ?? run.DefinitionId,
                run.Trigger,
                state,
                run.OperationId,
                run.RequestedBy,
                run.CreatedAtUtc,
                run.ScheduledForUtc,
                run.StartedAtUtc,
                run.FinishedAtUtc,
                run.Attempt,
                (definition?.Retries ?? 0) + 1,
                Progress(run),
                run.ErrorId,
                run.ErrorMessage,
                run.TraceId,
                run.ServerName,
                ParseInput(run.InputJson),
                run.UpdatedAtUtc,
                [.. events.Select(e => new JobRunEventDto(e.AtUtc, e.State, e.Attempt, e.Reason, e.ErrorId))],
                JobRunAttempts.From(events),
                new JobRunActionsDto(canManage && IsRetryable(state), canManage && IsCancellable(state))));
        }

        public Task<Results<Accepted<JobRunAcceptedDto>, ProblemHttpResult>> Retry(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Run id.")] string runId,
            HttpContext http,
            JobSubmissionProcessor processor,
            IJobManagementStore store,
            CancellationToken cancellationToken) =>
            ChangeRunAsync(JobSubmissionAction.Retry, runId, http, processor, store, cancellationToken);

        public Task<Results<Accepted<JobRunAcceptedDto>, ProblemHttpResult>> Cancel(
            [Description("The worker's service name, e.g. `sales`.")] string service,
            [Description("Run id.")] string runId,
            HttpContext http,
            JobSubmissionProcessor processor,
            IJobManagementStore store,
            CancellationToken cancellationToken) =>
            ChangeRunAsync(JobSubmissionAction.Cancel, runId, http, processor, store, cancellationToken);

        /// <summary>
        /// Retry and cancel: recorded as a submission and decided under its lock (the run's state rules, then Hangfire),
        /// so a replay of the key never retries twice (docs/plans/BACKGROUND-JOBS-PLAN.md §8).
        /// </summary>
        private async Task<Results<Accepted<JobRunAcceptedDto>, ProblemHttpResult>> ChangeRunAsync(
            JobSubmissionAction action,
            string runId,
            HttpContext http,
            JobSubmissionProcessor processor,
            IJobManagementStore store,
            CancellationToken cancellationToken)
        {
            var run = await store.FindRunAsync(runId, cancellationToken);
            if (run is null)
            {
                return RunNotFound(runId);
            }

            var outcome = await processor.SubmitAsync(Submission(http, action, runId, run.DefinitionId, UserId(http.User), null), cancellationToken);
            return ToResult(http, outcome);
        }

        private async Task<Results<NoContent, ProblemHttpResult>> SetPausedAsync(
            string id,
            bool paused,
            HttpContext http,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            RecurringJobRegistrar recurringJobs,
            TimeProvider time,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (!registry.TryGet(id, out var definition))
            {
                return DefinitionNotFound(id);
            }

            var action = paused ? "Pause" : "Resume";
            var userId = UserId(http.User);
            if (definition.Kind != JobKind.Recurring)
            {
                const string reason = "Only recurring jobs have a schedule to pause or resume.";
                await RejectAsync(store, logger, action, ScheduleEntity, id, id, definition.Name, userId, reason, cancellationToken);
                return Problem(StatusCodes.Status409Conflict, "Conflict", reason, "jobs.definition.not-recurring");
            }

            // JOB_SCHEDULES, the audit entry and Hangfire's recurring job in one transaction under the definition's row
            // lock, which every pod's sync also takes (PR 9 review finding 6).
            await store.SetPausedAsync(id, paused, userId, time.GetUtcNow().UtcDateTime, before => new JobAuditEntry(
                ScheduleEntity, id, definition.Name, AuditOperations.Updated,
                before == paused
                    ? [Fact("Action", action), Fact("Outcome", "NoChange"), Fact("Definition", id)]
                    : [Fact("Action", action), Fact("Outcome", "Accepted"), Fact("Definition", id), new AuditPropertyChange("Paused", Bool(before), Bool(paused))]),
                isPaused => recurringJobs.Apply(definition, isPaused),
                cancellationToken);
            Accepted(logger, action, id, userId, null);
            return TypedResults.NoContent();
        }

        private async Task<IReadOnlyList<JobDefinitionDto>> DescribeAsync(
            IReadOnlyList<JobDefinition> definitions,
            ClaimsPrincipal user,
            JobDefinitionRegistry registry,
            IJobManagementStore store,
            JobStorage storage,
            IPermissionChecker permissions,
            DateTime nowUtc,
            CancellationToken cancellationToken)
        {
            var schedules = await store.SchedulesAsync(cancellationToken);
            var lastRuns = await store.LastRunsAsync([.. definitions.Select(d => d.Id)], cancellationToken);
            var recurring = definitions.Where(d => d.Kind == JobKind.Recurring).Select(d => d.Id).ToList();
            var next = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
            if (recurring.Count > 0)
            {
                using var connection = storage.GetConnection();
                foreach (var job in connection.GetRecurringJobs(recurring).Where(j => !j.Removed))
                {
                    next[job.Id] = job.NextExecution is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null;
                }
            }

            var canManage = permissions.HasAny(user, [managePermission]);
            return [.. definitions.Select(definition =>
            {
                registry.TryGetRegistration(definition.Id, out var registration);
                var paused = schedules.TryGetValue(definition.Id, out var schedule) && schedule.Paused;
                var isRecurring = definition.Kind == JobKind.Recurring;
                lastRuns.TryGetValue(definition.Id, out var last);
                return new JobDefinitionDto(
                    definition.Id,
                    definition.Name,
                    definition.NameAr,
                    definition.Description,
                    definition.DescriptionAr,
                    definition.Kind,
                    definition.Cron,
                    isRecurring ? definition.TimeZone : null,
                    definition.ManualRun,
                    definition.AllowConcurrent,
                    definition.Retries,
                    (int)Math.Ceiling(definition.Timeout.TotalSeconds),
                    definition.Queue,
                    paused,
                    paused ? schedule!.ChangedBy : null,
                    paused ? schedule!.ChangedAtUtc : null,
                    isRecurring && !paused ? next.GetValueOrDefault(definition.Id) : null,
                    last is null ? null : new JobLastRunDto(last.RunId, JobRunStates.Effective(last, nowUtc), last.CreatedAtUtc, last.FinishedAtUtc),
                    JobInputSchema.Describe(registration.InputType),
                    new JobDefinitionActionsDto(
                        canManage && definition.ManualRun,
                        canManage && definition.ManualRun,
                        canManage && isRecurring && !paused,
                        canManage && isRecurring && paused));
            })];
        }

        private static async Task RejectAsync(
            IJobManagementStore store,
            ILogger logger,
            string action,
            string entityType,
            string entityId,
            string definitionId,
            string? label,
            string? userId,
            string reason,
            CancellationToken cancellationToken,
            params AuditPropertyChange[] more)
        {
            Rejected(logger, action, definitionId, userId, reason);
            await store.AuditAsync(new JobAuditEntry(entityType, entityId, label, AuditOperations.Updated,
                [Fact("Action", action), Fact("Outcome", "Rejected"), Fact("Definition", definitionId), Fact("Reason", reason), .. more]), cancellationToken);
        }

        /// <summary>The action as a submission: the caller, the request's key and trace id, and what it is on.</summary>
        private static JobSubmissionRequest Submission(HttpContext http, JobSubmissionAction action, string target, string definitionId, string? userId, string? requestJson) =>
            new(
                action,
                target,
                definitionId,
                userId ?? "anonymous",
                http.RequestServices.GetRequiredService<AuditRecorder>().CurrentActor().Name,
                // Present: WithIdempotency(required: true) refuses the request without it.
                http.Request.Headers[IdempotencyEndpointExtensions.HeaderName].ToString(),
                requestJson,
                Activity.Current?.TraceId.ToHexString());

        private Results<Accepted<JobRunAcceptedDto>, ProblemHttpResult> ToResult(HttpContext http, JobSubmissionOutcome outcome) => outcome switch
        {
            JobSubmissionOutcome.Accepted accepted => AcceptedRun(http, accepted.RunId),
            JobSubmissionOutcome.Rejected rejected => Problem(
                rejected.Status, rejected.Status == StatusCodes.Status404NotFound ? "Not found" : "Conflict", rejected.Detail, rejected.Code),
            JobSubmissionOutcome.KeyReused => PlatformProblems.IdempotencyKeyReused(),
            _ => PlatformProblems.IdempotencyInProgress(http.Response),
        };

        private Accepted<JobRunAcceptedDto> AcceptedRun(HttpContext http, string runId)
        {
            var statusUrl = $"{http.Request.PathBase}/jobs/{serviceName}/runs/{Uri.EscapeDataString(runId)}";
            return TypedResults.Accepted(statusUrl, new JobRunAcceptedDto(runId, statusUrl));
        }

        private static JobRunDto ToDto(JobRun run, JobDefinitionRegistry registry, DateTime nowUtc)
        {
            registry.TryGet(run.DefinitionId, out var definition);
            return new JobRunDto(
                run.RunId,
                run.DefinitionId,
                definition?.Name ?? run.DefinitionId,
                definition?.NameAr ?? run.DefinitionId,
                run.Trigger,
                JobRunStates.Effective(run, nowUtc),
                run.OperationId,
                run.RequestedBy,
                run.CreatedAtUtc,
                run.ScheduledForUtc,
                run.StartedAtUtc,
                run.FinishedAtUtc,
                run.Attempt,
                Progress(run),
                run.ErrorId,
                run.ErrorMessage);
        }

        private static JobProgressDto? Progress(JobRun run) =>
            run.ProgressAtUtc is { } at ? new JobProgressDto(run.ProgressStep, run.ProgressDone ?? 0, run.ProgressTotal, at) : null;

        private static JsonElement? ParseInput(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static bool IsRetryable(JobRunState state) => state is JobRunState.Failed or JobRunState.Cancelled;

        private static bool IsCancellable(JobRunState state) => state is JobRunState.Scheduled or JobRunState.Queued or JobRunState.Running;

        /// <summary>The operator's user id (<c>sub</c> of the platform's access token).</summary>
        private static string? UserId(ClaimsPrincipal user) =>
            user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        private static AuditPropertyChange Fact(string property, string? value) => new(property, null, value);

        private static string Bool(bool value) => value ? "true" : "false";

        private static ProblemHttpResult DefinitionNotFound(string id) =>
            Problem(StatusCodes.Status404NotFound, "Not found", $"There is no job definition '{id}'.", "jobs.definition.not-found");

        private static ProblemHttpResult RunNotFound(string runId) =>
            Problem(StatusCodes.Status404NotFound, "Not found", $"There is no run '{runId}'.", "jobs.run.not-found");

        private static ProblemHttpResult Problem(int status, string title, string detail, string code) =>
            TypedResults.Problem(new ProblemDetails { Status = status, Title = title, Detail = detail, Extensions = { ["codes"] = new[] { code } } });

        private static ProblemHttpResult ValidationProblem(Dictionary<string, string[]> errors, string code) =>
            TypedResults.Problem(new ValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "One or more validation errors occurred.",
                Extensions = { ["codes"] = new[] { code } },
            });
    }
}

/// <summary>A run's attempts, derived from its events (JOB_RUN_EVENTS).</summary>
internal static class JobRunAttempts
{
    /// <summary>
    /// The attempts, from the events: each Running event starts one; the next event ends it (a final state, or the
    /// Scheduled state of an automatic retry, which means the attempt failed).
    /// </summary>
    public static IReadOnlyList<JobRunAttemptDto> From(IReadOnlyList<JobRunEvent> events)
    {
        var attempts = new List<JobRunAttemptDto>();
        JobRunEvent? started = null;
        foreach (var e in events)
        {
            if (started is not null && e.State != JobRunState.Running)
            {
                var outcome = e.State switch
                {
                    JobRunState.Succeeded or JobRunState.Skipped or JobRunState.Failed or JobRunState.Cancelled => e.State,
                    JobRunState.Scheduled when e.ErrorId is not null => JobRunState.Failed,
                    _ => (JobRunState?)null,
                };
                var failed = outcome == JobRunState.Failed;
                attempts.Add(new JobRunAttemptDto(started.Attempt, started.AtUtc, e.AtUtc, outcome, failed ? e.ErrorId : null, failed ? StripRetryPrefix(e.Reason) : null));
                started = null;
            }
            else if (started is not null)
            {
                // Running again without an end: the worker stopped and another one took the run over.
                attempts.Add(new JobRunAttemptDto(started.Attempt, started.AtUtc, e.AtUtc, null, null, null));
                started = null;
            }

            if (e.State == JobRunState.Running)
            {
                started = e;
            }
        }

        if (started is not null)
        {
            attempts.Add(new JobRunAttemptDto(started.Attempt, started.AtUtc, null, JobRunState.Running, null, null));
        }

        return attempts;
    }

    /// <summary>"Retry attempt 1 of 3: &lt;message&gt;" → "&lt;message&gt;".</summary>
    private static string? StripRetryPrefix(string? reason)
    {
        const string prefix = "Retry attempt ";
        if (reason is null || !reason.StartsWith(prefix, StringComparison.Ordinal))
        {
            return reason;
        }

        var colon = reason.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? reason[(colon + 2)..] : reason;
    }
}
