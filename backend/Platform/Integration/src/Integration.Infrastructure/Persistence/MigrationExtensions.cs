using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Persistence;

public static class MigrationExtensions
{
    /// <summary>Applies pending EF Core migrations to the INTEGRATION schema.</summary>
    public static async Task MigrateIntegrationDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
    }
}
