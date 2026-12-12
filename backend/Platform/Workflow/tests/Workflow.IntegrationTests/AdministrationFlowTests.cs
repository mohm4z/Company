using BB.Messaging.Outbox;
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
using Workflow.Infrastructure.Workers;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// What an administrator keeps and what follows from it: settings a definition reads, a calendar its deadlines are
/// counted on, notices to the people of a group, the audit of those changes, and the round that deletes what is no
/// longer kept. Through the real host over a real database, with a clock the test moves.
/// </summary>
public sealed class AdministrationFlowTests : IAsyncLifetime
{
    /// <summary>
    /// A check with a deadline read from a setting and counted in the working hours of the calendar "office". A
    /// setting sends a case to a review first. Supervisors hear when the check is late and when it is done.
    /// </summary>
    private const string Hours = """
        {
          "schemaVersion": 1,
          "key": "buying.hours",
          "owner": "buying",
          "calendar": "office",
          "name": { "en": "Check in working hours", "ar": "تدقيق في ساعات العمل" },
          "steps": [
            { "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } },
            { "code": "ROUTE", "kind": "route", "name": { "en": "Route", "ar": "توجيه" } },
            { "code": "REVIEW", "kind": "task", "name": { "en": "Review", "ar": "مراجعة" },
              "task": { "title": { "en": "Review first", "ar": "مراجعة أولا" }, "actors": { "groups": ["SUPERVISORS"] } } },
            { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
              "task": { "title": { "en": "Check the order", "ar": "تدقيق الطلب" }, "actors": { "groups": ["CLERKS"] },
                        "sla": { "setting": "check.sla" }, "businessTime": true,
                        "escalation": [
                          { "after": "PT0S", "action": "notify", "to": { "groups": ["SUPERVISORS"] }, "template": "check-overdue" } ] } },
            { "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "ROUTE", "trigger": "automatic", "order": 1 },
            { "code": "FIRST_REVIEW", "from": "ROUTE", "to": "REVIEW", "trigger": "automatic", "order": 1,
              "condition": { "field": "settings.review.needed", "op": "eq", "value": true } },
            { "code": "STRAIGHT", "from": "ROUTE", "to": "CHECK", "trigger": "automatic", "order": 2 },
            { "code": "REVIEWED", "from": "REVIEW", "to": "CHECK", "trigger": "manual", "order": 1, "name": { "en": "Reviewed", "ar": "روجع" } },
            { "code": "FINISH", "from": "CHECK", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Finish", "ar": "إنهاء" },
              "effects": [ { "do": "notify", "to": { "starter": true, "groups": ["SUPERVISORS"] }, "template": "check-done" } ] }
          ]
        }
        """;

    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Clerk = Guid.Parse("c1111111-1111-1111-1111-111111111111");
    private static readonly Guid FirstSupervisor = Guid.Parse("51111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondSupervisor = Guid.Parse("52222222-2222-2222-2222-222222222222");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    /// <summary>Sunday 13 December 2026, 08:00 in Riyadh: the first minute of the working week.</summary>
    private readonly ManualTime _clock = new(new DateTimeOffset(2026, 12, 13, 5, 0, 0, TimeSpan.Zero));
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
            ["Workflow:Retention:HistoryDays"] = "30",
            ["Workflow:Retention:MessagingDays"] = "7",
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

        foreach (var (person, group) in new[] { (Clerk, "CLERKS"), (FirstSupervisor, "SUPERVISORS"), (SecondSupervisor, "SUPERVISORS") })
        {
            var record = new PersonRecord("buying", person, null, [(group, "*")], []);
            Assert.True((await In(services => services.GetRequiredService<DirectoryService>().UpsertAsync(record, default))).IsSuccess);
        }

        // Sunday to Thursday, 08:00 to 16:00 in Riyadh; Monday 14 December is a holiday.
        var office = new CalendarInput(
            "Asia/Riyadh",
            new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday" }.ToDictionary(day => day, _ => new[] { "08:00-16:00" }),
            new Dictionary<string, string[]> { ["2026-12-14"] = [] });
        var written = await Admin(service => service.PutCalendarAsync("*", "office", office, Requester, default));
        Assert.True(written.IsSuccess, string.Join("; ", written.Errors));
        Assert.True((await Admin(service => service.PutSettingAsync("*", "check.sla", null, "\"PT10H\"", Requester, default))).IsSuccess);

        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(Hours, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.DoesNotContain(imported.Value.Findings, finding => finding.Severity == "Error");
        var published = await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default));
        Assert.True(published.IsSuccess, string.Join("; ", published.Errors));
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_deadline_is_read_from_a_setting_and_counted_in_working_hours()
    {
        // Ten working hours from Sunday 08:00: eight on Sunday, none on the holiday, two on Tuesday.
        var first = Assert.Single((await Case(await Start("H-1"))).Tasks);
        Assert.Equal(Riyadh(15, 10), first.DueAtUtc);

        // The value of the definition's owner wins over the value for everyone.
        Assert.True((await Admin(service => service.PutSettingAsync("buying", "check.sla", null, "\"PT2H\"", Requester, default))).IsSuccess);
        Assert.Equal(Riyadh(13, 10), Assert.Single((await Case(await Start("H-2"))).Tasks).DueAtUtc);

        // A case already open keeps the deadline it was given.
        Assert.Equal(Riyadh(15, 10), Assert.Single((await Case(first.CaseId)).Tasks).DueAtUtc);

        // Without the setting the deadline cannot be known: the start is refused and nothing is written.
        Assert.True((await Admin(service => service.DeleteSettingAsync("buying", "check.sla", null, default))).IsSuccess);
        Assert.True((await Admin(service => service.DeleteSettingAsync("*", "check.sla", null, default))).IsSuccess);
        var refused = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.hours", "H-3", null, null, null, Requester, null), default));
        Assert.False(refused.IsSuccess);
        Assert.Equal(2, await In(services => services.GetRequiredService<WorkflowDbContext>().Cases.CountAsync()));
    }

    [Fact]
    public async Task A_condition_reads_a_setting()
    {
        Assert.Equal("CHECK", (await Case(await Start("R-1"))).Step);

        Assert.True((await Admin(service => service.PutSettingAsync("buying", "review.needed", null, "true", Requester, default))).IsSuccess);
        Assert.Equal("REVIEW", (await Case(await Start("R-2"))).Step);

        // A value written for another scope is not the value of a case at the common scope.
        Assert.True((await Admin(service => service.PutSettingAsync("buying", "review.needed", null, "false", Requester, default))).IsSuccess);
        Assert.True((await Admin(service => service.PutSettingAsync("buying", "review.needed", "BRANCH-7", "true", Requester, default))).IsSuccess);
        Assert.Equal("CHECK", (await Case(await Start("R-3"))).Step);
    }

    [Fact]
    public async Task A_suspended_case_keeps_the_working_time_it_had_left()
    {
        var id = await Start("S-1");

        // Two working hours pass, eight are left; the case then waits over the holiday.
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.True((await In(services => services.GetRequiredService<CaseService>().SuspendAsync(id, "audit", Requester, null, default))).IsSuccess);
        _clock.Advance(Riyadh(16, 8) - _clock.GetUtcNow().UtcDateTime);
        Assert.True((await In(services => services.GetRequiredService<CaseService>().ResumeAsync(id, "audit over", Requester, null, default))).IsSuccess);

        // Eight working hours from Wednesday 08:00 end the same day at 16:00.
        var due = await In(services => services.GetRequiredService<WorkflowDbContext>().Timers
            .Where(timer => timer.CaseId == id && timer.Kind == TimerKind.TaskDue).Select(timer => timer.DueAt).SingleAsync());
        Assert.Equal(Riyadh(16, 16), due);
    }

    [Fact]
    public async Task A_notice_goes_to_each_person_of_a_group()
    {
        var id = await Start("N-1");

        // The deadline passes: the first entry of the chain tells the supervisors, one by one.
        _clock.Advance(Riyadh(15, 10) - _clock.GetUtcNow().UtcDateTime);
        Assert.True(await _app.Services.GetRequiredService<WorkerRounds>().FireDueTimersAsync(default) >= 1);
        var late = Assert.Single(await Notices("check-overdue"));
        Assert.Contains(FirstSupervisor.ToString(), late);
        Assert.Contains(SecondSupervisor.ToString(), late);
        Assert.DoesNotContain(Clerk.ToString(), late);

        // The action that ends the check tells the starter and the supervisors.
        var task = Assert.Single((await Case(id)).Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        var done = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("FINISH", null, null, null), default));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        var finished = Assert.Single(await Notices("check-done"));
        Assert.Contains(Requester.ToString(), finished);
        Assert.Contains(FirstSupervisor.ToString(), finished);
        Assert.Contains(SecondSupervisor.ToString(), finished);
    }

    [Fact]
    public async Task Settings_and_calendars_are_checked_listed_and_audited()
    {
        var admin = new Func<Func<AdministrationService, Task<BB.Domain.Result<SettingDto>>>, Task<BB.Domain.Result<SettingDto>>>(Admin);
        Assert.Equal(WorkflowErrors.Setting.Invalid.Code, Assert.Single((await admin(service => service.PutSettingAsync("buying", "not a key", null, "1", Requester, default))).Errors).Code);
        Assert.Equal(WorkflowErrors.Setting.Invalid.Code, Assert.Single((await admin(service => service.PutSettingAsync("buying", "limit", null, "{ broken", Requester, default))).Errors).Code);
        Assert.Equal(WorkflowErrors.Setting.Invalid.Code, Assert.Single((await admin(service => service.PutSettingAsync("Not An Owner", "limit", null, "1", Requester, default))).Errors).Code);
        Assert.Equal(WorkflowErrors.Setting.NotFound, Assert.Single((await Admin(service => service.DeleteSettingAsync("buying", "limit", null, default))).Errors));

        var bad = await Admin(service => service.PutCalendarAsync(
            "buying", "night", new CalendarInput("Mars/Olympus", new Dictionary<string, string[]> { ["Funday"] = ["25:00-26:00"] }, new Dictionary<string, string[]> { ["14-12-2026"] = [] }), Requester, default));
        Assert.Equal(3, bad.Errors.Count);
        Assert.All(bad.Errors, error => Assert.Equal(WorkflowErrors.Calendar.Invalid.Code, error.Code));
        Assert.Equal(WorkflowErrors.Calendar.NotFound, Assert.Single((await Admin(service => service.GetCalendarAsync("buying", "night", default))).Errors));

        var before = await AuditEntries();
        Assert.True((await admin(service => service.PutSettingAsync("buying", "limit", null, "5000", Requester, default))).IsSuccess);
        var changed = await admin(service => service.PutSettingAsync("buying", "limit", null, "7000", Requester, default));
        Assert.Equal(7000, changed.Value.Value.GetInt32());
        Assert.Equal(before + 2, await AuditEntries());

        var settings = await Admin(service => service.SettingsAsync("buying", default));
        Assert.Equal(("buying", "limit", "*"), Assert.Single(settings).Key3());
        var office = (await Admin(service => service.GetCalendarAsync("*", "office", default))).Value;
        Assert.Equal(("Asia/Riyadh", 5, 1), (office.TimeZone, office.Week.Count, office.Days.Count));
        Assert.Single(await Admin(service => service.CalendarsAsync(default)));
    }

    [Fact]
    public async Task The_retention_round_deletes_what_is_no_longer_kept()
    {
        var old = await Finish("K-1");
        _clock.Advance(TimeSpan.FromDays(31));
        var recent = await Finish("K-2");
        var open = await Start("K-3");
        var rounds = _app.Services.GetRequiredService<IBackgroundRounds>();
        Assert.Contains(rounds.Rounds, round => round.Name == "retention");

        var swept = await rounds.RunAsync("retention", default);
        Assert.Equal(RoundResult.Completed, swept!.Result);
        Assert.True(swept.Handled > 0);

        // The case that closed more than thirty days ago is gone with everything of its own; the others stay whole.
        Assert.Equal(WorkflowErrors.Case.NotFound, Assert.Single((await In(services => services.GetRequiredService<CaseService>().GetAsync(old, Requester, default))).Errors));
        await In(async services =>
        {
            var db = services.GetRequiredService<WorkflowDbContext>();
            Assert.False(await db.History.AnyAsync(line => line.CaseId == old));
            Assert.False(await db.Tasks.AnyAsync(task => task.CaseId == old));
            Assert.False(await db.Timers.AnyAsync(timer => timer.CaseId == old));
            Assert.True(await db.History.AnyAsync(line => line.CaseId == recent));
            return true;
        });
        Assert.Equal("Completed", (await Case(recent)).Status);
        Assert.Equal("Running", (await Case(open)).Status);

        // The round ran a moment ago: a second start does nothing, on this pod or another.
        Assert.Equal(new RoundOutcome(RoundResult.Deferred, 0), await rounds.RunAsync("retention", default));
    }

    private static DateTime Riyadh(int day, int hour) => new DateTime(2026, 12, day, hour, 0, 0, DateTimeKind.Utc).AddHours(-3);

    private async Task<Guid> Start(string businessKey)
    {
        var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
            new StartCaseInput("buying.hours", businessKey, null, null, null, Requester, null), default));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value.Case.Id;
    }

    private async Task<Guid> Finish(string businessKey)
    {
        var id = await Start(businessKey);
        var task = Assert.Single((await Case(id)).Tasks);
        Assert.True((await In(services => services.GetRequiredService<TaskService>().ClaimAsync(task.Id, Clerk, default))).IsSuccess);
        var done = await In(services => services.GetRequiredService<TaskService>().CompleteAsync(task.Id, Clerk, new ActionInput("FINISH", null, null, null), default));
        Assert.True(done.IsSuccess, string.Join("; ", done.Errors));
        return id;
    }

    private async Task<CaseDto> Case(Guid id)
    {
        var found = await In(services => services.GetRequiredService<CaseService>().GetAsync(id, Requester, default));
        Assert.True(found.IsSuccess, string.Join("; ", found.Errors));
        return found.Value;
    }

    private Task<T> Admin<T>(Func<AdministrationService, Task<T>> body) =>
        In(services => body(services.GetRequiredService<AdministrationService>()));

    /// <summary>The notices of one template that left for the other systems, as they were written.</summary>
    private Task<List<string>> Notices(string template) =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>()
            .Where(message => message.EventType == "TaskNotificationRequested" && message.Payload.Contains(template))
            .Select(message => message.Payload).ToListAsync());

    private Task<int> AuditEntries() =>
        In(services => services.GetRequiredService<WorkflowDbContext>().Set<OutboxMessage>().CountAsync(message => message.Topic == "audit.entries.v1"));

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }
}

internal static class SettingDtoExtensions
{
    public static (string Owner, string Key, string Scope) Key3(this SettingDto setting) => (setting.Owner, setting.Key, setting.Scope);
}
