using Microsoft.AspNetCore.Builder;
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
using Workflow.Infrastructure.Persistence;
using Workflow.TestSupport;

namespace Workflow.IntegrationTests;

/// <summary>
/// A round has a time budget: when it is spent the round takes no new item, frees what it claimed and did not reach,
/// and says that work is left. The clock of this test moves by itself each time it is read.
/// </summary>
public sealed class RoundBudgetFlowTests : IAsyncLifetime
{
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly SteppingTime _clock = new(new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero));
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
            // A lease of a day: a timer the round did not reach is free again only when the round releases it.
            ["Workflow:Workers:LeaseSeconds"] = "86400",
            ["Workflow:Workers:RoundBudgetSeconds"] = "30",
        });
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.AddWorkflowService((_, options) => options.UseSqlite(_connection));
        builder.Services.AddScoped<ICallerPermissions>(_ => new GrantedPermissions(CaseService.ReadAllPermission));
        _app = builder.Build();
        _app.MapWorkflowService();
        await In(async services =>
        {
            await services.GetRequiredService<WorkflowDbContext>().Database.EnsureCreatedAsync();
            return true;
        });

        var imported = await In(services => services.GetRequiredService<DefinitionService>().ImportAsync(SampleDocuments.SignOff, null, Requester, default));
        Assert.True(imported.IsSuccess, string.Join("; ", imported.Errors));
        Assert.True((await In(services => services.GetRequiredService<DefinitionService>().PublishAsync(imported.Value.Definition.Id, Requester, default))).IsSuccess);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task A_round_that_runs_out_of_time_says_so_and_frees_what_it_did_not_reach()
    {
        // Four sign-offs: twenty hours later each has a reminder that is due.
        for (var number = 1; number <= 4; number++)
        {
            var started = await In(services => services.GetRequiredService<CaseService>().StartAsync(
                new StartCaseInput("buying.sign-off", $"SO-{number}", null, null, null, Requester, null), default));
            Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        }

        _clock.Advance(TimeSpan.FromHours(20));
        var operations = new Func<IServiceProvider, OperationsService>(services => services.GetRequiredService<OperationsService>());

        // Every look at the clock costs ten seconds: the budget of thirty is spent after the first timer.
        _clock.Step = TimeSpan.FromSeconds(10);
        var first = await In(services => operations(services).RunRoundAsync("timers", default));
        _clock.Step = TimeSpan.Zero;
        Assert.Equal(new RoundRunDto("timers", 1, "Partial", 3), first.Value);

        // The three it did not reach were released, not left to their lease of a day: the next run fires them.
        Assert.Equal(new RoundRunDto("timers", 3, "Completed", 0), (await In(services => operations(services).RunRoundAsync("timers", default))).Value);
        Assert.Equal(new RoundRunDto("timers", 0, "Completed", 0), (await In(services => operations(services).RunRoundAsync("timers", default))).Value);
    }

    /// <summary>One request: its own scope, so its own unit of work.</summary>
    private async Task<T> In<T>(Func<IServiceProvider, Task<T>> body)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await body(scope.ServiceProvider);
    }

    /// <summary>A clock that moves forward by <see cref="Step"/> each time it is read, and when the test moves it.</summary>
    private sealed class SteppingTime(DateTimeOffset start) : TimeProvider
    {
        private long _utcTicks = start.UtcTicks;
        private long _stepTicks;

        public TimeSpan Step
        {
            get => new(Volatile.Read(ref _stepTicks));
            set => Volatile.Write(ref _stepTicks, value.Ticks);
        }

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Add(ref _utcTicks, Volatile.Read(ref _stepTicks)) - Volatile.Read(ref _stepTicks), TimeSpan.Zero);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _utcTicks, by.Ticks);
    }
}
