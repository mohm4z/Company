using BB.Infrastructure.Jobs;
using BB.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Workflow.Infrastructure.Persistence;

namespace Workflow.IntegrationTests;

/// <summary>
/// The real <see cref="WorkflowDbContext"/> model on an in-memory SQLite database, with the job lock and the outbox
/// registered the way the service registers them. SQLite has no schemas, so the WORKFLOW schema name is dropped; the
/// tables and their columns are as mapped. The Oracle run needs <c>COMPANY_ORACLE_TEST_CONNECTION</c> (a later stage).
/// </summary>
internal sealed class SqliteWorkflowDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public SqliteWorkflowDatabase()
    {
        // One open connection keeps the in-memory database alive for the life of the test.
        _connection.Open();
        var services = new ServiceCollection();
        services.AddDbContext<WorkflowDbContext>(options => options.UseSqlite(_connection));
        services.AddJobLock<WorkflowDbContext>();
        services.AddKafkaOutbox<WorkflowDbContext>();
        Services = services.BuildServiceProvider();

        using var scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().Database.EnsureCreated();
    }

    public ServiceProvider Services { get; }

    public void Dispose()
    {
        Services.Dispose();
        _connection.Dispose();
    }
}
