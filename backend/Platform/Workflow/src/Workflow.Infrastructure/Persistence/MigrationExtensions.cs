using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Workflow.Infrastructure.Persistence;

public static class MigrationExtensions
{
    /// <summary>Applies pending EF Core migrations to the WORKFLOW schema.</summary>
    public static async Task MigrateWorkflowDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        // Online table redefinition can outlast the API command timeout. This scope exists only for migrations.
        db.Database.SetCommandTimeout(Math.Max(db.Database.GetCommandTimeout() ?? 0, 600));
        await db.Database.MigrateAsync(cancellationToken);
    }
}
