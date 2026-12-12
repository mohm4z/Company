using BB.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The <c>schema</c> readiness check (docs/plans/WORKFLOW-PLAN.md §6.7): a pod is not ready while a migration of its build is
/// not applied. Run on SQLite with a migration that lives in this test assembly, so the answer does not depend on which
/// migrations the service has.
/// </summary>
public sealed class SchemaReadinessTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ServiceProvider _services;

    public SchemaReadinessTests()
    {
        // One open connection keeps the in-memory database alive for the life of the test.
        _connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<WorkflowDbContext>(options => options.UseSqlite(
            _connection,
            sqlite => sqlite.MigrationsAssembly(typeof(ProbeMigration).Assembly.GetName().Name)));
        _services = services.BuildServiceProvider();
    }

    [Fact]
    public async Task Not_ready_while_a_migration_is_pending()
    {
        var result = await Check().CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains(ProbeMigration.Id, result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ready_once_every_migration_is_applied()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().Database.MigrateAsync();
        }

        var result = await Check().CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task Not_ready_and_no_exception_when_the_database_cannot_be_asked()
    {
        // A container without the database context stands for any failure to ask: readiness answers, it never throws.
        using var empty = new ServiceCollection().BuildServiceProvider();
        var check = new SchemaReadinessCheck(empty.GetRequiredService<IServiceScopeFactory>(), Options.Create(new DatabaseOptions()));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.NotNull(result.Exception);
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private SchemaReadinessCheck Check() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new DatabaseOptions { ReadinessTimeout = TimeSpan.FromSeconds(45) }));
}

/// <summary>A migration of this test assembly only: it changes nothing, so the tests have one migration to leave pending or to apply.</summary>
[DbContext(typeof(WorkflowDbContext))]
[Migration(Id)]
public sealed class ProbeMigration : Migration
{
    public const string Id = "20260101000000_Probe";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }
}
