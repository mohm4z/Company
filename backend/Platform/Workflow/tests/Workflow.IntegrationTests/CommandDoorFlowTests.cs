using BB.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Contracts;
using Workflow.Contracts.Commands;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The rules of the Kafka door (docs/WORKFLOW-PLAN.md §6.5): a command is applied only when its client system is
/// registered and owns what the command names. Through the real host over a real database; the commands are the
/// records a client system sends, handed to the door the Kafka consumer hands them to.
/// </summary>
public sealed class CommandDoorFlowTests : IAsyncLifetime
{
    /// <summary>A pick in the stores: a job reserves the goods, then the case waits to hear that they were picked.</summary>
    private const string Pick = """
        {
          "schemaVersion": 1,
          "key": "stores.pick",
          "owner": "stores",
          "name": { "en": "Pick", "ar": "تجهيز" },
          "access": { "clients": ["selling"] },
          "variables": { "note": { "type": "string" } },
          "messages": [ { "name": "picked" } ],
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "RESERVE", "kind": "job", "name": { "en": "Reserve", "ar": "حجز" }, "job": { "type": "stores.reserve" } },
            { "code": "WAIT", "kind": "wait", "name": { "en": "Wait", "ar": "انتظار" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" },
            { "code": "BROKEN", "kind": "end", "name": { "en": "Broken", "ar": "تعذر" }, "outcome": "BROKEN" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "RESERVE", "trigger": "automatic", "order": 1 },
            { "code": "RESERVED", "from": "RESERVE", "to": "WAIT", "trigger": "jobCompleted", "order": 1 },
            { "code": "FAILED", "from": "RESERVE", "to": "BROKEN", "trigger": "jobFailed", "order": 2 },
            { "code": "PICKED", "from": "WAIT", "to": "DONE", "trigger": "message", "order": 1, "message": "picked" }
          ]
        }
        """;

    /// <summary>An order of the buying system that calls the pick of the stores: the tree has two owners.</summary>
    private const string Order = """
        {
          "schemaVersion": 1,
          "key": "buying.order",
          "owner": "buying",
          "name": { "en": "Order", "ar": "طلب" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "PICK", "kind": "call", "name": { "en": "Pick", "ar": "تجهيز" }, "call": { "definition": "stores.pick" } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "PICK", "trigger": "automatic", "order": 1 },
            { "code": "PICKED", "from": "PICK", "to": "DONE", "trigger": "joined", "order": 1 }
          ]
        }
        """;

    private static readonly Guid Importer = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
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
            // The stores own the pick and may name the person they act for; selling is listed by the pick and may
            // not; buying owns the order; people writes the directory. "nobody" is not registered.
            ["Workflow:Clients:stores:MayActForPeople"] = "true",
            ["Workflow:Clients:selling:MayActForPeople"] = "false",
            ["Workflow:Clients:buying:MayWriteDirectory"] = "false",
            ["Workflow:Clients:people:MayWriteDirectory"] = "true",
        });
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        foreach (var document in new[] { Pick, Order })
        {
            var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Importer, default));
            Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
            Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
            var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Importer, default));
            Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
        }
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_command_of_a_client_that_is_not_registered_is_refused()
    {
        var refused = await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("nobody", "stores.pick", "P-1", "{}"), default));

        Assert.Equal(WorkflowErrors.Client.Unknown, Assert.Single(refused.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
    }

    [Fact]
    public async Task A_case_is_started_by_the_owner_of_its_definition_or_by_a_client_the_definition_lists()
    {
        var stranger = await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("buying", "stores.pick", "P-1", "{}"), default));
        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(stranger.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));

        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}"), default))).IsSuccess);
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("selling", "stores.pick", "P-2", "{}"), default))).IsSuccess);
        Assert.Equal(
            ["selling", "stores"],
            await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Select(c => c.StartedByClient!).OrderBy(client => client).ToListAsync()));
    }

    [Fact]
    public async Task A_second_start_on_a_business_key_tells_a_stranger_nothing()
    {
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}"), default))).IsSuccess);

        var again = await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("buying", "stores.pick", "P-1", "{}"), default));

        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(again.Errors));
    }

    [Fact]
    public async Task A_client_that_does_not_own_a_case_cannot_cancel_it_change_it_answer_its_job_or_send_it_a_message()
    {
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}"), default))).IsSuccess);
        var (caseId, jobId) = await In(async services =>
        {
            var job = await services.GetRequiredService<WorkflowDbContext>().Jobs.SingleAsync();
            return (job.CaseId, job.Id);
        });
        var key = WorkflowKeys.Case("stores.pick", "P-1");

        Result[] refusals =
        [
            await Door(door => door.ApplyAsync(WorkflowCommands.CancelCase("buying", "stores.pick", "P-1", "not mine"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.CancelCase("buying", key, caseId, "not mine"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.UpdateCaseVariables("buying", "stores.pick", "P-1", "{\"note\":\"x\"}"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.UpdateCaseVariables("buying", key, caseId, "{\"note\":\"x\"}"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.CompleteJob("buying", key, jobId, 1, "{}"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.FailJob("buying", key, jobId, 1, "BROKEN", null, retry: false), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.DeliverMessage("buying", "stores.pick", "P-1", Guid.NewGuid(), "picked", "{}"), default)),
            await Door(door => door.ApplyAsync(WorkflowCommands.DeliverMessage("buying", key, caseId, Guid.NewGuid(), "picked", "{}"), default)),
            // No case is open for this key, so the live definition is asked: it is not the stranger's either.
            await Door(door => door.ApplyAsync(WorkflowCommands.DeliverMessage("buying", "stores.pick", "P-9", Guid.NewGuid(), "picked", "{}"), default)),
        ];

        Assert.All(refusals, refusal => Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(refusal.Errors)));
        var untouched = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.SingleAsync());
        Assert.Equal((CaseStatus.Running, "RESERVE", "{}"), (untouched.Status, untouched.Step, untouched.Data));
        // The only receipt is the one of the owner's start: a refusal leaves none.
        Assert.StartsWith("cmd:stores:", (await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.SingleAsync())).RequestKey, StringComparison.Ordinal);

        // The owner is heard, and so is a client the definition lists.
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.CompleteJob("stores", key, jobId, 1, "{}"), default))).IsSuccess);
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.DeliverMessage("selling", "stores.pick", "P-1", Guid.NewGuid(), "picked", "{}"), default))).IsSuccess);
        var closed = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.SingleAsync());
        Assert.Equal((CaseStatus.Completed, "DONE"), (closed.Status, closed.Step));
    }

    [Fact]
    public async Task A_called_case_is_cancelled_by_the_owner_of_the_tree_and_its_job_is_answered_by_its_own_owner()
    {
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("buying", "buying.order", "O-1", "{}"), default))).IsSuccess);
        var (childId, jobId) = await In(async services =>
        {
            var job = await services.GetRequiredService<WorkflowDbContext>().Jobs.SingleAsync();
            return (job.CaseId, job.Id);
        });
        var key = WorkflowKeys.Case("buying.order", "O-1");

        // The job belongs to the pick of the stores: the buying system, which owns the tree, does not answer it.
        var notTheWorker = await Door(door => door.ApplyAsync(WorkflowCommands.CompleteJob("buying", key, jobId, 1, "{}"), default));
        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(notTheWorker.Errors));

        // The called case is part of the buying system's tree: the stores do not cancel it, the buying system does.
        var notTheOwner = await Door(door => door.ApplyAsync(WorkflowCommands.CancelCase("stores", key, childId, "not mine"), default));
        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(notTheOwner.Errors));

        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.CompleteJob("stores", key, jobId, 1, "{}"), default))).IsSuccess);
        Assert.Equal("WAIT", await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.Where(c => c.Id == childId).Select(c => c.Step).SingleAsync()));
    }

    [Fact]
    public async Task The_person_a_command_names_is_heard_only_from_a_client_that_may_act_for_people()
    {
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}", Clerk), default))).IsSuccess);
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("selling", "stores.pick", "P-2", "{}", Clerk), default))).IsSuccess);

        var starters = await In(services => services.GetRequiredService<WorkflowDbContext>().Cases
            .OrderBy(c => c.BusinessKey).Select(c => new { c.StartedByClient, c.StartedBy }).ToListAsync());

        Assert.Equal(("stores", (Guid?)Clerk), (starters[0].StartedByClient, starters[0].StartedBy));
        Assert.Equal(("selling", (Guid?)null), (starters[1].StartedByClient, starters[1].StartedBy));
    }

    [Fact]
    public async Task People_are_written_only_by_a_client_with_that_right_and_under_its_own_code()
    {
        PersonGroup[] groups = [new("CLERKS", "*")];

        var refused = await Door(door => door.ApplyAsync(WorkflowCommands.UpsertPerson("buying", Clerk, "Clerk", groups, []), default));
        Assert.Equal(WorkflowErrors.Client.NotOwner, Assert.Single(refused.Errors));
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().Memberships.CountAsync()));

        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.UpsertPerson("people", Clerk, "Clerk", groups, []), default))).IsSuccess);
        var membership = await In(services => services.GetRequiredService<WorkflowDbContext>().Memberships.SingleAsync());
        Assert.Equal(("people", Clerk, "CLERKS"), (membership.Source, membership.Subject, membership.GroupCode));
    }

    [Fact]
    public async Task A_command_sent_again_with_its_id_is_applied_once()
    {
        var first = Guid.NewGuid();
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}", commandId: first), default))).IsSuccess);
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.CancelCase("stores", "stores.pick", "P-1", "closed"), default))).IsSuccess);

        // The business key is free again, and the same command comes back in a new envelope: nothing starts.
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}", commandId: first), default))).IsSuccess);
        Assert.Equal(1, await Cases());

        // The same id from another client is another command, and so is a new id.
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("selling", "stores.pick", "P-2", "{}", commandId: first), default))).IsSuccess);
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}"), default))).IsSuccess);
        Assert.Equal(3, await Cases());
        Assert.True(await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.AnyAsync(row => row.RequestKey == $"cmd:stores:{first:D}")));
    }

    [Fact]
    public async Task A_refused_command_leaves_no_receipt_and_is_judged_again()
    {
        var id = Guid.NewGuid();
        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "not json", commandId: id), default))).IsFailure);
        Assert.Equal(0, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));

        Assert.True((await Door(door => door.ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}", commandId: id), default))).IsSuccess);
        Assert.Equal(1, await Cases());

        var nameless = WorkflowCommands.StartCase("stores", "stores.pick", "P-7", "{}") with { CommandId = Guid.Empty };
        Assert.Equal(WorkflowErrors.Client.CommandIdRequired, Assert.Single((await Door(door => door.ApplyAsync(nameless, default))).Errors));
    }

    [Fact]
    public async Task The_receipt_and_what_the_command_changed_are_one_save()
    {
        var id = Guid.NewGuid();
        await In(async services =>
        {
            // As the Kafka consumer does: it saves once, together with its inbox row.
            services.GetRequiredService<CaseRunner>().DeferSave = true;
            var started = await services.GetRequiredService<CommandDoor>().ApplyAsync(WorkflowCommands.StartCase("stores", "stores.pick", "P-1", "{}", commandId: id), default);
            Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
            Assert.Equal(0, await Cases());

            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.Contains(db.ChangeTracker.Entries<AppliedRequest>(), entry => entry.State == EntityState.Added);
            await db.SaveChangesAsync();
            return true;
        });

        Assert.Equal(1, await Cases());
        Assert.Equal(1, await In(services => services.GetRequiredService<WorkflowDbContext>().AppliedRequests.CountAsync()));
    }

    private Task<int> Cases() => In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync());

    private Task<Result> Door(Func<CommandDoor, Task<Result>> command) => In(services => command(services.GetRequiredService<CommandDoor>()));

    /// <summary>One command: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
