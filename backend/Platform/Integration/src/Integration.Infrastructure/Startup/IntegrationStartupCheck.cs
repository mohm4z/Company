using System.Data.Common;
using Integration.Application.Abstractions;
using Integration.Infrastructure.Connectors;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Integration.Infrastructure.Startup;

/// <summary>
/// Refuses to start (every Integration host) when:
/// <list type="bullet">
/// <item>the connector registry has a problem (<see cref="ConnectorRegistry.Validate"/>);</item>
/// <item>a stored secret or partner key uses a master key id that <c>Integration:Secrets:Keys</c> does not list
/// (docs/plans/INTEGRATION-PLAN.md §10) — it could never be decrypted;</item>
/// <item>a binding points to a connection whose connector is not part of this build (§6).</item>
/// </list>
/// When the database cannot be read (Oracle down, schema not migrated yet) the database checks are skipped with a
/// warning: readiness reports the database, and the next start checks again.
/// </summary>
internal sealed partial class IntegrationStartupCheck(
    ConnectorRegistry registry, IServiceScopeFactory scopes, ILogger<IntegrationStartupCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var problems = registry.Validate().ToList();
        if (problems.Count == 0)
        {
            try
            {
                problems.AddRange(await CheckDatabaseAsync(cancellationToken));
            }
            catch (Exception exception) when (exception is DbException or InvalidOperationException or TimeoutException)
            {
                DatabaseNotChecked(logger, exception);
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Integration cannot start:" + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => " - " + p)));
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal async Task<IReadOnlyList<string>> CheckDatabaseAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var problems = new List<string>();

        var keyIds = await db.Secrets.AsNoTracking().Select(s => s.KeyId).Distinct().ToListAsync(cancellationToken);
        keyIds.AddRange(await db.PartnerKeys.AsNoTracking().Select(k => k.SecretKeyId).Distinct().ToListAsync(cancellationToken));
        foreach (var keyId in keyIds.Distinct(StringComparer.Ordinal).Where(id => !protector.IsKnownKey(id)))
        {
            problems.Add($"Stored secrets use key id '{keyId}', which is not in Integration:Secrets:Keys. Add the key back (inactive) or restore the right configuration.");
        }

        var bound = await (from binding in db.Bindings.AsNoTracking()
                           join connection in db.Connections.AsNoTracking() on binding.ConnectionId equals connection.Id
                           select new { binding.Id, connection.ConnectorId, ConnectionId = connection.Id })
            .ToListAsync(cancellationToken);
        foreach (var binding in bound.Where(b => registry.Find(b.ConnectorId) is null))
        {
            problems.Add($"Capability '{binding.Id}' is bound to connection '{binding.ConnectionId}', whose connector '{binding.ConnectorId}' is not part of this build.");
        }

        return problems;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Start-up check of stored secrets and bindings skipped: the INTEGRATION database cannot be read")]
    private static partial void DatabaseNotChecked(ILogger logger, Exception exception);
}
