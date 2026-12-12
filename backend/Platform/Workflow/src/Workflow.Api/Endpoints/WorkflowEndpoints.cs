using System.ComponentModel;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BB.Application.Security;
using BB.Domain;
using BB.Web;
using BB.Web.Idempotency;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Platform.Authorization.Client.Enforcement;
using Workflow.Api.Permissions;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;

namespace Workflow.Api.Endpoints;

public sealed record ImportDefinitionRequest(JsonElement Document, string? Scope);

public sealed record StartCaseRequest(string DefinitionKey, string? BusinessKey, string? Scope, int? Version, JsonElement? Variables);

/// <summary><c>StepVisit</c>: for a case action, the <c>stepVisit</c> of the case as it was read; a task action needs none.</summary>
public sealed record ActionRequest(string? Transition, JsonElement? Inputs, string? Comment, string? Reason, int? StepVisit = null);

/// <summary>The person a held task is handed to.</summary>
public sealed record DelegateRequest(Guid To, string? Comment);

/// <summary>The person a task is given to, or none to give it back to its candidates, and the reason.</summary>
public sealed record ReassignRequest(Guid? To, string? Reason);

public sealed record CancelCaseRequest(string? Reason);

public sealed record VariablesRequest(JsonElement? Variables);

public sealed record CompleteJobRequest(JsonElement? Result, Guid? LeaseToken = null);

/// <summary>Why a case is suspended or resumed.</summary>
public sealed record ReasonRequest(string? Reason);

/// <summary>Where an operator puts a case, and why.</summary>
public sealed record MoveCaseRequest(string? To, string? Reason);

/// <summary>The job types a worker serves, how many jobs it takes and for how long.</summary>
public sealed record ActivateJobsRequest(IReadOnlyList<string>? Types, int? Max, int? LeaseSeconds, string? Worker);

/// <summary>The lease a worker holds on a job and how much longer it needs.</summary>
public sealed record ExtendJobRequest(Guid LeaseToken, int? LeaseSeconds);

public sealed record FailJobRequest(string? ErrorCode, string? Message, bool? Retry = null, int? Attempt = null, Guid? LeaseToken = null);

public sealed record MessageRequest(Guid MessageId, string Name, Guid? CaseId, string? DefinitionKey, string? BusinessKey, string? Scope, JsonElement? Payload);

public sealed record PersonGroupRequest(string Code, string? Scope);

public sealed record PersonManagerRequest(string Relation, Guid Subject);

public sealed record SettingRequest(JsonElement? Value);

/// <summary>Which running cases to move: the ones of a definition on one version, to another version of it.</summary>
/// <param name="StepMap">The steps whose code changed: the code in the version the cases leave, to the code in the version they go to.</param>
public sealed record MigrationRequest(string DefinitionKey, string? Scope, int FromVersion, int ToVersion, Dictionary<string, string>? StepMap);

/// <summary>A calendar as it is written: an IANA time zone, the week (a day's name to its HH:mm-HH:mm intervals), the days that differ.</summary>
public sealed record CalendarRequest(string? TimeZone, Dictionary<string, string[]>? Week, Dictionary<string, string[]>? Days);

public sealed record PersonRequest(string? DisplayName, IReadOnlyList<PersonGroupRequest>? Groups, IReadOnlyList<PersonManagerRequest>? Managers);

/// <summary>The HTTP door of the service (docs/WORKFLOW-PLAN.md §6.1). Every path starts with /v1.</summary>
public static class WorkflowEndpoints
{
    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");

        // The document says of each operation what the service enforces and answers, read from where it is enforced and
        // answered: the permission from the metadata the authorization reads, the problems from the result of the handler.
        v1.AddOpenApiOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            var permissions = metadata.OfType<HasPermissionAttribute>()
                .SelectMany(required => required.Permissions)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (permissions.Length > 0)
            {
                operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
                operation.Extensions[RequiredPermissions] = new JsonNodeExtension(new JsonArray([.. permissions.Select(permission => (JsonNode)permission)]));
                var line = "Permission: " + string.Join(" or ", permissions.Select(permission => $"`{permission}`")) + ".";
                operation.Description = string.IsNullOrEmpty(operation.Description) ? line : operation.Description + " " + line;
            }

            // A handler that answers through a result answers its problems too: a rule refused the request (400), the
            // thing is not there or not the caller's to see (404), its state does not allow the request (409).
            var answersProblems = metadata.OfType<System.Reflection.MethodInfo>()
                .Any(method => method.ReturnType.ToString().Contains(nameof(ProblemHttpResult), StringComparison.Ordinal));
            if (answersProblems && operation.Responses is { } responses && responses.TryGetValue("401", out var problem))
            {
                foreach (var (status, text) in new[] { ("400", "Bad Request"), ("404", "Not Found"), ("409", "Conflict") })
                {
                    if (!responses.ContainsKey(status))
                    {
                        responses[status] = new OpenApiResponse { Description = text, Content = problem.Content };
                    }
                }
            }

            return Task.CompletedTask;
        });

        // A request that carries an Idempotency-Key leaves a receipt in the save that applies it, so a repeat is
        // recognised even when the first answer was never kept (a pod lost after the save, an answer too large to keep).
        v1.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!HttpMethods.IsGet(http.Request.Method)
                && http.Request.Headers.TryGetValue(IdempotencyEndpointExtensions.HeaderName, out var keys)
                && keys is [{ Length: > 0 and <= 128 } key])
            {
                var caller = http.User.FindFirst("sub")?.Value ?? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
                var text = $"{caller}\n{http.Request.Method}\n{http.Request.PathBase}{http.Request.Path}\n{key}";
                http.RequestServices.GetRequiredService<RequestReceipt>().Use("http:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
            }

            return await next(context);
        });

        var definitions = v1.MapGroup("/definitions").WithTags("Definitions");
        definitions.MapGet("/", async (DefinitionService service, CancellationToken ct) => TypedResults.Ok(await service.ListAsync(ct)))
            .WithName("ListDefinitions").WithSummary("List the definition versions")
            .RequirePermission(WorkflowPermissions.DefinitionsRead);
        definitions.MapGet("/{id:guid}", async (Guid id, DefinitionService service, CancellationToken ct) => Ok(await service.GetAsync(id, ct)))
            .WithName("GetDefinition").WithSummary("A definition version with its document and the findings of the validator")
            .RequirePermission(WorkflowPermissions.DefinitionsRead);
        definitions.MapPost("/", async (ImportDefinitionRequest request, DefinitionService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ImportAsync(request.Document.GetRawText(), request.Scope, user.UserId, ct)))
            .WithIdempotency()
            .WithName("ImportDefinition").WithSummary("Store a document as a new draft version of its key; an unchanged document creates no version")
            .RequirePermission(WorkflowPermissions.DefinitionsManage);
        definitions.MapPost("/{id:guid}/publish", async (
                    Guid id,
                    [Description("The rowVersion the caller read; the request is refused with 409 when the version changed since.")] long? expectedVersion,
                    DefinitionService service,
                    ICurrentUser user,
                    CancellationToken ct) =>
                Ok(await service.PublishAsync(id, user.UserId, ct, expectedVersion)))
            .WithIdempotency()
            .WithName("PublishDefinition").WithSummary("Publish a draft that passes every rule; the live version of the key is retired")
            .RequirePermission(WorkflowPermissions.DefinitionsPublish);
        definitions.MapPost("/{id:guid}/retire", async (
                    Guid id,
                    [Description("The rowVersion the caller read; the request is refused with 409 when the version changed since.")] long? expectedVersion,
                    DefinitionService service,
                    CancellationToken ct) =>
                Ok(await service.RetireAsync(id, ct, expectedVersion)))
            .WithIdempotency()
            .WithName("RetireDefinition").WithSummary("Take a published version out of use for new cases; the cases that run on it keep it")
            .RequirePermission(WorkflowPermissions.DefinitionsPublish);

        var cases = v1.MapGroup("/cases").WithTags("Cases");
        cases.MapPost("/", StartCase)
            .WithIdempotency()
            .WithName("StartCase").WithSummary("Start a case of a published definition")
            .WithDescription("201 for a new case. A business key that already has an open case answers that case with 200 when the caller may read it, and 409 Workflow.Case.AlreadyOpen when not. A repeat passes the same start rule as a first start.")
            .RequirePermission(WorkflowPermissions.CasesStart);
        cases.MapGet("/", async (
                [Description("true: only the cases the caller started.")] bool? mine,
                [Description("Rows to return, 1-200. Default 50.")] int? take,
                CaseService service, ICurrentUser user, CancellationToken ct) =>
                TypedResults.Ok(await service.ListAsync(user.UserId, mine == true, take ?? 50, ct)))
            .WithName("ListCases").WithSummary("List the cases the caller may read, newest first")
            .WithDescription("A caller reads the cases they started, the ones they have or had a task in, the ones a definition's access lets them read, and with Workflow.Cases.ReadAll every case.")
            .RequirePermission(WorkflowPermissions.CasesRead);
        cases.MapGet("/{id:guid}", async (Guid id, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.GetAsync(id, user.UserId, ct)))
            .WithName("GetCase").WithSummary("A case with its step, variables, open tasks and the actions the caller may take")
            .RequirePermission(WorkflowPermissions.CasesRead);
        cases.MapGet("/{id:guid}/history", async (Guid id, long? after, int? take, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.HistoryAsync(id, user.UserId, after, take, ct)))
            .WithName("GetCaseHistory").WithSummary("The record of a case, in order, a page at a time")
            .WithDescription("Up to take lines (200 when not said, 1000 at most) after the line whose seq is after. A page that comes back full is followed by asking again with the seq of its last line.")
            .RequirePermission(WorkflowPermissions.CasesRead);
        cases.MapPost("/{id:guid}/actions/{code}", async (Guid id, string code, ActionRequest? request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ActAsync(id, user.RequiredUserId, Action(code, request), ct)))
            .WithIdempotency()
            .WithName("ActOnCase").WithSummary("Take an action the current step offers on the case itself")
            .WithDescription("The body names `stepVisit`, as the case answered it when the action was offered (400 `Workflow.Action.StepVisitRequired` "
                + "without it). A case that has left that visit answers 409 `Workflow.Action.StepMoved`, also when its step now offers an action "
                + "of the same code: read the case again.")
            .RequirePermission(WorkflowPermissions.CasesAct);
        cases.MapPost("/{id:guid}/cancel", async (Guid id, CancelCaseRequest? request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.CancelAsync(id, request?.Reason ?? string.Empty, user.UserId, null, ct)))
            .WithIdempotency()
            .WithName("CancelCase").WithSummary("Stop a case; its open tasks and jobs are cancelled")
            .RequirePermission(WorkflowPermissions.CasesOperate);
        cases.MapPost("/{id:guid}/suspend", async (Guid id, ReasonRequest? request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.SuspendAsync(id, request?.Reason, user.UserId, null, ct)))
            .WithIdempotency()
            .WithName("SuspendCase").WithSummary("Stop a case and its whole tree for a while; nothing is lost")
            .WithDescription("Tasks cannot be worked, timers stop counting, and what client systems report meanwhile waits until the case is resumed.")
            .RequirePermission(WorkflowPermissions.CasesOperate);
        cases.MapPost("/{id:guid}/resume", async (Guid id, ReasonRequest? request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ResumeAsync(id, request?.Reason, user.UserId, null, ct)))
            .WithIdempotency()
            .WithName("ResumeCase").WithSummary("Let a suspended case run again; what waited meanwhile is applied")
            .RequirePermission(WorkflowPermissions.CasesOperate);
        cases.MapPost("/{id:guid}/move", async (Guid id, MoveCaseRequest request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.MoveAsync(id, request.To, request.Reason, user.UserId, null, ct)))
            .WithIdempotency()
            .WithName("MoveCase").WithSummary("An operator's repair: put the case at another step of its own flow")
            .RequirePermission(WorkflowPermissions.CasesOperate);
        cases.MapPost("/{id:guid}/variables", async (Guid id, VariablesRequest request, CaseService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.SetVariablesAsync(id, Raw(request.Variables), user.UserId, null, ct)))
            .WithIdempotency()
            .WithName("SetCaseVariables").WithSummary("Change variables of a case; the conditions of its step are evaluated again")
            .RequirePermission(WorkflowPermissions.CasesOperate);

        var tasks = v1.MapGroup("/tasks").WithTags("Tasks");
        tasks.MapGet("/", async (
                [Description("mine: the tasks the caller holds (default). available: the Ready tasks the caller may claim.")] string? view,
                [Description("Rows to return, 1-200. Default 50.")] int? take,
                TaskService service, ICurrentUser user, CancellationToken ct) =>
                TypedResults.Ok(await service.ListAsync(
                    string.Equals(view, "available", StringComparison.OrdinalIgnoreCase) ? TaskView.Available : TaskView.Mine, user.RequiredUserId, take ?? 50, ct)))
            .WithName("ListTasks").WithSummary("The caller's tasks, most urgent first")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapGet("/{id:guid}", async (Guid id, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.GetAsync(id, user.RequiredUserId, ct)))
            .WithName("GetTask").WithSummary("A task with the actions the caller may take on it")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapPost("/{id:guid}/claim", async (Guid id, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ClaimAsync(id, user.RequiredUserId, ct)))
            .WithIdempotency()
            .WithName("ClaimTask").WithSummary("Take a Ready task the caller is a candidate of")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapPost("/{id:guid}/release", async (Guid id, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ReleaseAsync(id, user.RequiredUserId, ct)))
            .WithIdempotency()
            .WithName("ReleaseTask").WithSummary("Give a held task back to its candidates")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapPost("/{id:guid}/complete", async (Guid id, ActionRequest request, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.CompleteAsync(id, user.RequiredUserId, Action(request.Transition ?? string.Empty, request), ct)))
            .WithIdempotency()
            .WithName("CompleteTask").WithSummary("Complete a task with one of its actions; the case moves on")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapPost("/{id:guid}/delegate", async (Guid id, DelegateRequest request, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.DelegateAsync(id, user.RequiredUserId, request.To, request.Comment, ct)))
            .WithIdempotency()
            .WithName("DelegateTask").WithSummary("Hand a held task to another person")
            .RequirePermission(WorkflowPermissions.TasksWork);
        tasks.MapPost("/{id:guid}/reassign", async (Guid id, ReassignRequest request, TaskService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ReassignAsync(id, user.RequiredUserId, request.To, request.Reason, ct)))
            .WithIdempotency()
            .WithName("ReassignTask").WithSummary("Give a task to a person, or back to its candidates; a reason is required")
            .RequirePermission(WorkflowPermissions.TasksAdminister);

        tasks.MapGet("/administer", async (
                [Description("Only the tasks of this definition.")] string? definitionKey,
                [Description("Only the tasks of this queue of the definition.")] string? queue,
                [Description("Rows to return, 1-200. Default 50.")] int? take,
                TaskService service, CancellationToken ct) =>
                TypedResults.Ok(await service.OpenAsync(definitionKey, queue, take ?? 50, ct)))
            .WithName("ListOpenTasks").WithSummary("Every open task, the most urgent first: for who administers tasks")
            .RequirePermission(WorkflowPermissions.TasksAdminister);

        v1.MapGet("/queues", async (TaskService service, CancellationToken ct) => TypedResults.Ok(await service.QueuesAsync(ct)))
            .WithTags("Tasks")
            .WithName("ListQueues").WithSummary("The queues of the published definitions, with what waits in each and what is held")
            .RequirePermission(WorkflowPermissions.TasksAdminister);

        var operations = v1.MapGroup("/operations").WithTags("Operations");
        operations.MapGet("/rounds", (OperationsService service) => TypedResults.Ok(service.Rounds()))
            .WithName("ListRounds").WithSummary("The background rounds of the service and how often each is meant to run")
            .RequirePermission(WorkflowPermissions.OperationsRead);
        operations.MapGet("/backlog", async (OperationsService service, CancellationToken ct) => TypedResults.Ok(await service.BacklogAsync(ct)))
            .WithName("GetBacklog").WithSummary("What waits now: due and failed timers, open jobs, tasks nobody holds, overdue tasks, open incidents, kept messages")
            .WithDescription("For an operator, when the service answers and work does not move. The measures on the meter Company.Workflow are fed from the same view every half minute.")
            .RequirePermission(WorkflowPermissions.OperationsRead);
        operations.MapPost("/rounds/{name}/run", async (string name, OperationsService service, CancellationToken ct) =>
                Ok(await service.RunRoundAsync(name, ct)))
            .WithIdempotency()
            .WithName("RunRound").WithSummary("Run one background round now")
            .WithDescription("For a scheduler outside the service, when the pods do not start the rounds themselves (Workflow:Workers:Enabled = false). Safe to call on several pods at once. A run stops taking new items after Workflow:Workers:RoundBudgetSeconds. The answer says how it ended: Completed, Partial (items are left for the next run) or Deferred (another pod runs the round now or ran it a moment ago).")
            .RequirePermission(WorkflowPermissions.OperationsManage);

        var migrations = v1.MapGroup("/migrations").WithTags("Operations");
        migrations.MapGet("/", async (int? take, MigrationService service, CancellationToken ct) => TypedResults.Ok(await service.ListAsync(take ?? 50, ct)))
            .WithName("ListMigrations").WithSummary("The plans that move running cases to another version, the newest first")
            .RequirePermission(WorkflowPermissions.OperationsRead);
        migrations.MapGet("/{id:guid}", async (Guid id, MigrationService service, CancellationToken ct) => Ok(await service.GetAsync(id, ct)))
            .WithName("GetMigration").WithSummary("A plan: how far it came, and the cases it refused with the reason")
            .RequirePermission(WorkflowPermissions.OperationsRead);
        migrations.MapPost("/", async (MigrationRequest request, MigrationService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.PlanAsync(
                    new MigrationInput(request.DefinitionKey, request.Scope, request.FromVersion, request.ToVersion, request.StepMap), user.UserId, ct)))
            .WithIdempotency()
            .WithName("PlanMigration").WithSummary("Plan the move of the running cases of one version to another, and check it against the cases as they stand")
            .WithDescription("Nothing moves yet. The answer says how many case trees were checked, how many can move, and why the others cannot.")
            .RequirePermission(WorkflowPermissions.OperationsManage);
        migrations.MapPost("/{id:guid}/execute", async (Guid id, MigrationService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.ExecuteAsync(id, user.UserId, ct)))
            .WithIdempotency()
            .WithName("ExecuteMigration").WithSummary("Hand the cases of a plan to the migration round, which moves them a batch at a time")
            .RequirePermission(WorkflowPermissions.OperationsManage);
        migrations.MapPost("/{id:guid}/cancel", async (Guid id, MigrationService service, CancellationToken ct) => Ok(await service.CancelAsync(id, ct)))
            .WithIdempotency()
            .WithName("CancelMigration").WithSummary("Stop a plan; the cases it moved stay moved")
            .RequirePermission(WorkflowPermissions.OperationsManage);

        var incidents = v1.MapGroup("/incidents").WithTags("Operations");
        incidents.MapGet("/", async (Guid? caseId, bool? all, int? take, OperationsService service, CancellationToken ct) =>
                TypedResults.Ok(await service.IncidentsAsync(caseId, all ?? false, take, ct)))
            .WithName("ListIncidents").WithSummary("The open incidents, the newest first; with all=true the closed ones too")
            .RequirePermission(WorkflowPermissions.OperationsRead);
        incidents.MapPost("/{id:guid}/resolve", async (Guid id, OperationsService service, ICurrentUser user, CancellationToken ct) =>
                Done(await service.ResolveIncidentAsync(id, user.UserId, ct)))
            .WithIdempotency()
            .WithName("ResolveIncident").WithSummary("Say the cause of an incident is gone; the engine tries again what the incident stopped")
            .RequirePermission(WorkflowPermissions.OperationsManage);

        var jobs = v1.MapGroup("/jobs").WithTags("Jobs");
        jobs.MapPost("/activate", async (ActivateJobsRequest request, JobService service, CancellationToken ct) =>
                Ok(await service.ActivateAsync(request.Types, request.Max, request.LeaseSeconds, request.Worker, ct)))
            .WithIdempotency()
            .WithName("ActivateJobs").WithSummary("A worker takes jobs of the types it serves, each for a while")
            .WithDescription("Each job comes with a lease token; only the jobs this call took are returned. A lease that runs out frees the job for another worker. A suspended case gives out no job until it is resumed.")
            .RequirePermission(WorkflowPermissions.JobsWork);
        jobs.MapPost("/{id:guid}/extend", async (Guid id, ExtendJobRequest request, JobService service, CancellationToken ct) =>
                Done(await service.ExtendAsync(id, request.LeaseToken, request.LeaseSeconds, ct)))
            .WithIdempotency()
            .WithName("ExtendJob").WithSummary("Keep a job longer; only the worker that holds the lease may")
            .WithDescription("409 Workflow.Job.LeaseLost when the token is not the one of the lease or the lease has run out.")
            .RequirePermission(WorkflowPermissions.JobsWork);
        jobs.MapPost("/{id:guid}/complete", async (Guid id, CompleteJobRequest? request, JobService service, CancellationToken ct) =>
                Done(await service.CompleteAsync(id, Raw(request?.Result), request?.LeaseToken, null, ct)))
            .WithIdempotency()
            .WithName("CompleteJob").WithSummary("Report the result of a job; the case leaves the job step")
            .WithDescription("A job taken with activate is reported with its lease token: without it, or with another worker's, 409 Workflow.Job.LeaseLost. A result reported after the lease ran out is accepted while no other worker took the job.")
            .RequirePermission(WorkflowPermissions.JobsWork);
        jobs.MapPost("/{id:guid}/fail", async (Guid id, FailJobRequest request, JobService service, CancellationToken ct) =>
                Done(await service.FailAsync(
                    id, new JobFailure(request.ErrorCode ?? "FAILED", request.Message, request.Retry ?? false, request.Attempt, request.LeaseToken), null, pull: true, ct)))
            .WithIdempotency()
            .WithName("FailJob").WithSummary("Report that an attempt of a job failed")
            .WithDescription("The transition of this error code is taken; else, with retry, another attempt is offered after a growing wait; else the transition of any failure; else the job stops as an incident. A job taken with activate is failed with its lease token while the lease runs: otherwise 409 Workflow.Job.LeaseLost.")
            .RequirePermission(WorkflowPermissions.JobsWork);

        v1.MapPost("/messages", async (MessageRequest request, MessageService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.DeliverAsync(
                    new MessageInput(request.MessageId, request.Name, request.CaseId, request.DefinitionKey, request.BusinessKey, request.Scope, Raw(request.Payload), user.UserId, null),
                    ct)))
            .WithIdempotency()
            .WithTags("Messages")
            .WithName("DeliverMessage").WithSummary("Deliver a named message to the case that waits for it, or open a case with it")
            .WithDescription("Addressed by caseId, or by definitionKey with businessKey. The message id makes a repeat harmless: it answers Duplicate.")
            .RequirePermission(WorkflowPermissions.MessagesSend);

        v1.MapPut("/directory/{source}/people/{subject:guid}", async (string source, Guid subject, PersonRequest request, DirectoryService service, CancellationToken ct) =>
                Done(await service.UpsertAsync(
                    new PersonRecord(
                        source,
                        subject,
                        request.DisplayName,
                        [.. (request.Groups ?? []).Select(group => (group.Code, group.Scope ?? "*"))],
                        [.. (request.Managers ?? []).Select(manager => (manager.Relation, manager.Subject))]),
                    ct)))
            .WithTags("Directory")
            .WithName("UpsertPerson").WithSummary("Set a person's groups and managers as one client system knows them")
            .RequirePermission(WorkflowPermissions.DirectoryManage);

        var settings = v1.MapGroup("/settings").WithTags("Administration");
        settings.MapGet("/", async (string? owner, AdministrationService service, CancellationToken ct) =>
                TypedResults.Ok(await service.SettingsAsync(owner, ct)))
            .WithName("ListSettings").WithSummary("The settings the definitions read by key")
            .RequirePermission(WorkflowPermissions.DefinitionsRead);
        settings.MapPut("/{owner}/{key}", async (string owner, string key, string? scope, SettingRequest request, AdministrationService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.PutSettingAsync(owner, key, scope, Raw(request.Value), user.UserId, ct)))
            .WithName("PutSetting").WithSummary("Write the value of a setting for one client system, or * for every one")
            .WithDescription("A definition reads it as settings.<key>, or as a duration with { \"setting\": \"<key>\" }. The value for the definition's owner at the case's scope wins, then the owner's for every scope, then everyone's.")
            .RequirePermission(WorkflowPermissions.SettingsManage);
        settings.MapDelete("/{owner}/{key}", async (string owner, string key, string? scope, AdministrationService service, CancellationToken ct) =>
                Done(await service.DeleteSettingAsync(owner, key, scope, ct)))
            .WithName("DeleteSetting").WithSummary("Remove a setting")
            .RequirePermission(WorkflowPermissions.SettingsManage);

        var calendars = v1.MapGroup("/calendars").WithTags("Administration");
        calendars.MapGet("/", async (AdministrationService service, CancellationToken ct) => TypedResults.Ok(await service.CalendarsAsync(ct)))
            .WithName("ListCalendars").WithSummary("The calendars deadlines in business time are counted on")
            .RequirePermission(WorkflowPermissions.DefinitionsRead);
        calendars.MapGet("/{owner}/{code}", async (string owner, string code, AdministrationService service, CancellationToken ct) =>
                Ok(await service.GetCalendarAsync(owner, code, ct)))
            .WithName("GetCalendar").WithSummary("One calendar")
            .RequirePermission(WorkflowPermissions.DefinitionsRead);
        calendars.MapPut("/{owner}/{code}", async (string owner, string code, CalendarRequest request, AdministrationService service, ICurrentUser user, CancellationToken ct) =>
                Ok(await service.PutCalendarAsync(owner, code, new CalendarInput(request.TimeZone, request.Week, request.Days), user.UserId, ct)))
            .WithName("PutCalendar").WithSummary("Write a calendar whole: its time zone, its week and the days that differ")
            .WithDescription("A definition names its calendar by code; the one of its owner is used, else the one written for *, else the default of the configuration.")
            .RequirePermission(WorkflowPermissions.SettingsManage);

        return app;
    }

    /// <summary>The extension of an operation of the document that names the permissions it asks for (any one of them).</summary>
    public const string RequiredPermissions = "x-required-permissions";

    /// <summary>
    /// Where a case is read, as the caller reaches the service: behind the gateway the path begins with the prefix the
    /// gateway forwards (`/api/workflow`), which the request carries as its path base.
    /// </summary>
    public static string CaseLocation(HttpRequest request, Guid caseId)
    {
        ArgumentNullException.ThrowIfNull(request);
        return $"{request.PathBase}/v1/cases/{caseId:D}";
    }

    private static async Task<Results<Created<StartedCaseDto>, Ok<StartedCaseDto>, ProblemHttpResult>> StartCase(
        StartCaseRequest request, CaseService service, ICurrentUser user, HttpContext http, CancellationToken cancellationToken)
    {
        var result = await service.StartAsync(
            new StartCaseInput(request.DefinitionKey, request.BusinessKey, request.Scope, request.Version, Raw(request.Variables), user.UserId, null),
            cancellationToken);
        if (result.IsFailure)
        {
            return result.ToWorkflowProblem();
        }

        return result.Value.Created ? TypedResults.Created(CaseLocation(http.Request, result.Value.Case.Id), result.Value) : TypedResults.Ok(result.Value);
    }

    private static ActionInput Action(string code, ActionRequest? request) => new(code, Raw(request?.Inputs), request?.Comment, request?.Reason, request?.StepVisit);

    private static string? Raw(JsonElement? element) =>
        element is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value ? value.GetRawText() : null;

    private static Results<Ok<T>, ProblemHttpResult> Ok<T>(Result<T> result) =>
        result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToWorkflowProblem();

    private static Results<Ok, ProblemHttpResult> Done(Result result) =>
        result.IsSuccess ? TypedResults.Ok() : result.ToWorkflowProblem();

    /// <summary>403 when a rule of the definition refuses this person; the platform's problem for everything else.</summary>
    private static ProblemHttpResult ToWorkflowProblem(this Result result)
    {
        var first = result.Errors[0];
        return WorkflowErrors.IsForbidden(first)
            ? TypedResults.Problem(new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Forbidden",
                Detail = first.Message,
                Extensions = { ["codes"] = new[] { first.Code } },
            })
            : result.ToProblem();
    }
}
