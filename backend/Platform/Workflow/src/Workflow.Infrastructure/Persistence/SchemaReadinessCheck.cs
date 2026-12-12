using System.Data.Common;
using BB.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Workflow.Infrastructure.Persistence;

/// <summary>
/// Readiness: every migration this build carries is applied to the WORKFLOW schema (docs/plans/WORKFLOW-PLAN.md §6.7). A pod
/// that starts before the migration job of its release has finished takes no request, instead of failing on a table or
/// a column that is not there yet. It stands beside the platform's <c>database</c> check, which only opens a connection.
/// On a database made from the model instead of by migrations (a SQLite test host) every migration counts as pending:
/// such a host leaves this check out.
/// </summary>
internal sealed class SchemaReadinessCheck(IServiceScopeFactory scopeFactory, IOptions<DatabaseOptions> options) : IHealthCheck
{
    public const string Name = "schema";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Value.ReadinessTimeout);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var pending = (await db.Database.GetPendingMigrationsAsync(timeout.Token)).ToList();
            return pending.Count == 0
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"{pending.Count} migration(s) not applied yet, the first is {pending[0]}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"No answer about the schema within {options.Value.ReadinessTimeout.TotalSeconds:0.#} s.");
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("Cannot read which migrations are applied.", exception);
        }
    }
}
