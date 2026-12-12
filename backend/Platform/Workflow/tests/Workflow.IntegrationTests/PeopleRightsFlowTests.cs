using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Workflow.Api;
using Workflow.Application.Features;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Cases;
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// Who a task may go to. An administrator hands a task only to a person the step has an action for (F-011), and the
/// manager of a person is found when the same action that opens the manager's task names that person (F-021).
/// </summary>
public sealed class PeopleRightsFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");
    private static readonly Guid Colleague = Guid.Parse("c2222222-2222-2222-2222-222222222222");
    private static readonly Guid Supervisor = Guid.Parse("c3333333-3333-3333-3333-333333333333");
    private static readonly Guid Employee = Guid.Parse("e1111111-1111-1111-1111-111111111111");
    private static readonly Guid Boss = Guid.Parse("b1111111-1111-1111-1111-111111111111");

    /// <summary>Only a clerk signs this one.</summary>
    private static readonly string ClerkSignOff = SampleDocuments.SignOff
        .Replace("\"buying.sign-off\"", "\"buying.clerk-sign-off\"", StringComparison.Ordinal)
        .Replace("\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1,",
            "\"from\": \"SIGN\", \"to\": \"SIGNED\", \"trigger\": \"manual\", \"order\": 1, \"rights\": { \"allow\": { \"groups\": [\"CLERKS\"] } },", StringComparison.Ordinal);

    /// <summary>The starter names an employee, and the manager of that employee answers.</summary>
    private const string Leave = """
        {
          "schemaVersion": 1,
          "key": "buying.leave",
          "owner": "buying",
          "name": { "en": "Leave", "ar": "إجازة" },
          "variables": { "employee": { "type": "string" } },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "FILL", "kind": "task", "name": { "en": "Fill", "ar": "تعبئة" },
              "task": { "title": { "en": "Name the employee", "ar": "حدد الموظف" }, "actors": { "starter": true }, "fallback": { "groups": ["CLERKS"] } } },
            { "code": "ASK", "kind": "task", "name": { "en": "Ask", "ar": "سؤال" },
              "task": { "title": { "en": "Answer the request", "ar": "أجب عن الطلب" },
                "actors": { "managerOf": { "of": { "$": "vars.employee" } } }, "fallback": { "groups": ["CLERKS"] } } },
            { "code": "ANSWERED", "kind": "end", "name": { "en": "Answered", "ar": "تمت الإجابة" }, "outcome": "ANSWERED" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "FILL", "trigger": "automatic", "order": 1 },
            { "code": "SEND", "from": "FILL", "to": "ASK", "trigger": "manual", "order": 1, "name": { "en": "Send", "ar": "إرسال" },
              "form": [ { "key": "employee", "label": { "en": "Employee", "ar": "الموظف" }, "type": "text" } ] },
            { "code": "DONE", "from": "ASK", "to": "ANSWERED", "trigger": "manual", "order": 1, "name": { "en": "Answer", "ar": "إجابة" } }
          ]
        }
        """;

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
        });
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        PersonRecord[] people =
        [
            new("buying", Clerk, null, [("CLERKS", "*")], []),
            new("buying", Colleague, null, [("CLERKS", "*")], []),
            new("buying", Supervisor, null, [("SUPERVISORS", "*")], []),
            new("buying", Employee, null, [], [("line", Boss)]),
        ];
        foreach (var person in people)
        {
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(person, default))).IsSuccess);
        }

        await Publish(SampleDocuments.SignOff);
        await Publish(ClerkSignOff);
        await Publish(Leave);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task An_administrator_does_not_hand_a_task_to_a_person_the_step_has_no_action_for()
    {
        var started = await Start("buying.clerk-sign-off", "CS-1");
        var task = Assert.Single(started.Case.Tasks).Id;
        Assert.True((await Tasks(service => service.ClaimAsync(task, Clerk, default))).IsSuccess);

        // The supervisor is in the directory, and not as a clerk. Before: the administrator could hand them the task,
        // and it stopped there, since the step has no action for them.
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single((await Tasks(service => service.ReassignAsync(task, Requester, Supervisor, "cover", default))).Errors));
        Assert.Equal(Clerk, (await Tasks(service => service.GetAsync(task, Clerk, default))).Value.Assignee);

        // Another clerk gets it and signs.
        var handed = await Tasks(service => service.ReassignAsync(task, Requester, Colleague, "cover", default));
        Assert.True(handed.IsSuccess, string.Join("; ", handed.Errors));
        Assert.True((await Tasks(service => service.CompleteAsync(task, Colleague, new ActionInput("DONE", null, null, null), default))).IsSuccess);
    }

    [Fact]
    public async Task An_administrator_still_hands_a_task_to_a_person_who_is_no_candidate_when_the_step_has_an_action_for_them()
    {
        // The plan keeps the administrator's reassignment as the way out of a stale directory: on a step whose
        // action is open to its holder, a person outside the candidate group gets the task and completes it.
        var started = await Start("buying.sign-off", "SO-1");
        var task = Assert.Single(started.Case.Tasks).Id;

        var handed = await Tasks(service => service.ReassignAsync(task, Requester, Supervisor, "cover", default));
        Assert.True(handed.IsSuccess, string.Join("; ", handed.Errors));
        Assert.True((await Tasks(service => service.CompleteAsync(task, Supervisor, new ActionInput("DONE", null, null, null), default))).IsSuccess);
    }

    [Fact]
    public async Task A_task_goes_to_the_manager_of_a_person_the_same_action_names()
    {
        var started = await Start("buying.leave", null);
        var fill = Assert.Single(started.Case.Tasks).Id;

        // The employee is named in the same command that opens the manager's task. Before: their links were not read,
        // and the task went to the fallback group.
        var sent = await Tasks(service => service.CompleteAsync(fill, Requester, new ActionInput("SEND", "{\"employee\":\"" + Employee.ToString("D") + "\"}", null, null), default));
        Assert.True(sent.IsSuccess, string.Join("; ", sent.Errors));
        var ask = await In(services => services.GetRequiredService<WorkflowDbContext>().Tasks.AsNoTracking().SingleAsync(task => task.CaseId == started.Case.Id && task.Step == "ASK"));
        var candidate = Assert.Single(ask.Candidates);
        Assert.Equal((CandidateKind.User, Boss.ToString("D")), (candidate.Kind, candidate.Value));

        // The manager takes it; the requester is no candidate.
        Assert.False((await Tasks(service => service.ClaimAsync(ask.Id, Requester, default))).IsSuccess);
        Assert.True((await Tasks(service => service.ClaimAsync(ask.Id, Boss, default))).IsSuccess);
    }

    private async Task Publish(string document)
    {
        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(document, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
        Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
    }

    private async Task<StartedCaseDto> Start(string definitionKey, string? businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput(definitionKey, businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private Task<BB.Domain.Result<TaskDto>> Tasks(Func<TaskService, Task<BB.Domain.Result<TaskDto>>> call) =>
        In(services => call(services.GetRequiredService<TaskService>()));

    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}
