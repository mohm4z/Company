using System.Data.Common;
using BB.Application.Caching;
using Integration.Application.Abstractions;
using Integration.Application.Features.Configuration;
using Integration.Connectors.Abstractions.Settings;
using Integration.Domain.Bindings;
using Integration.Domain.Connections;
using Integration.Domain.Partners;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Integration.Infrastructure.Seeding;

/// <summary>
/// Applies <see cref="SeedOptions"/> at start (Integration.Api only): creates missing connections (settings validated
/// against the connector's schema), sets secrets that are not set, creates missing bindings. Never changes what exists.
/// A seed entry that is wrong is logged and skipped; a database that is not reachable is logged, and the next start
/// tries again. Two pods seeding at once: the loser's insert fails on the primary key and is ignored.
/// </summary>
internal sealed partial class IntegrationSeeder(
    IServiceScopeFactory scopes, IOptions<SeedOptions> seed, ILogger<IntegrationSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var options = seed.Value;
        if (options.IsEmpty)
        {
            return;
        }

        try
        {
            await SeedAsync(options, cancellationToken);
        }
        catch (Exception exception) when (exception is DbException or DbUpdateException or InvalidOperationException or TimeoutException)
        {
            SeedFailed(logger, exception);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    internal async Task SeedAsync(SeedOptions options, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<IntegrationDbContext>();
        var catalog = services.GetRequiredService<IConnectorCatalog>();
        var protector = services.GetRequiredService<ISecretProtector>();
        var application = services.GetRequiredService<IntegrationApplicationOptions>();
        var now = services.GetRequiredService<IClock>().UtcNow;
        var touched = new List<string>();

        foreach (var entry in options.Connections)
        {
            var connector = catalog.Find(entry.ConnectorId);
            if (connector is null)
            {
                SeedSkipped(logger, entry.Id, $"connector '{entry.ConnectorId}' is not part of this build");
                continue;
            }

            var connection = await db.Connections.FirstOrDefaultAsync(c => c.Id == entry.Id, cancellationToken);
            if (connection is null)
            {
                var settings = ConnectorSettings.Validate(connector, entry.SettingsJson, application.EnforceAllowedHosts);
                if (!settings.IsValid)
                {
                    SeedSkipped(logger, entry.Id, "settings: " + string.Join("; ", settings.Errors.Select(e => $"{e.Field} {e.Message}")));
                    continue;
                }

                var created = Connection.Create(entry.Id, connector.Id, entry.Name, settings.Json!, entry.Enabled, now, Actor.System);
                if (created.IsFailure)
                {
                    SeedSkipped(logger, entry.Id, string.Join("; ", created.Errors.Select(e => e.Message)));
                    continue;
                }

                db.Connections.Add(created.Value);
                touched.Add(entry.Id);
                ConnectionSeeded(logger, entry.Id, connector.Id);
            }

            foreach (var (name, value) in entry.Secrets)
            {
                if (!connector.SecretNames.Contains(name, StringComparer.Ordinal) || string.IsNullOrEmpty(value))
                {
                    SeedSkipped(logger, entry.Id, $"secret '{name}' is not a secret of connector '{connector.Id}' or is empty");
                    continue;
                }

                var exists = await db.Secrets.AnyAsync(s => s.ConnectionId == entry.Id && s.Name == name, cancellationToken)
                    || db.Secrets.Local.Any(s => s.ConnectionId == entry.Id && s.Name == name);
                if (!exists)
                {
                    db.Secrets.Add(ConnectionSecret.Create(entry.Id, name, protector.Protect(value), now, Actor.System));
                    touched.Add(entry.Id);
                    SecretSeeded(logger, entry.Id, name);
                }
            }
        }

        var bindingsChanged = false;
        foreach (var entry in options.Bindings)
        {
            if (await db.Bindings.AnyAsync(b => b.Id == entry.CapabilityId, cancellationToken))
            {
                continue;
            }

            var connection = db.Connections.Local.FirstOrDefault(c => c.Id == entry.ConnectionId)
                ?? await db.Connections.FirstOrDefaultAsync(c => c.Id == entry.ConnectionId, cancellationToken);
            var connector = connection is null ? null : catalog.Find(connection.ConnectorId);
            if (connector is null || !connector.Capabilities().Contains(entry.CapabilityId, StringComparer.Ordinal))
            {
                SeedSkipped(logger, entry.CapabilityId, $"binding: connection '{entry.ConnectionId}' is missing or does not serve the capability");
                continue;
            }

            db.Bindings.Add(Binding.Create(entry.CapabilityId, entry.ConnectionId, entry.Enabled, now, Actor.System));
            bindingsChanged = true;
            BindingSeeded(logger, entry.CapabilityId, entry.ConnectionId);
        }

        var partnersTouched = await SeedPartnersAsync(db, catalog, protector, options, now, cancellationToken);

        if (touched.Count == 0 && !bindingsChanged && partnersTouched.Count == 0)
        {
            return;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Another pod seeded the same rows first.
            SeedRace(logger, exception);
            return;
        }

        var cache = services.GetRequiredService<ICacheInvalidator>();
        var tags = touched.Distinct(StringComparer.Ordinal).Select(IntegrationCache.ConnectionTag).ToList();
        if (bindingsChanged)
        {
            tags.Add(IntegrationCache.BindingsTag);
        }

        tags.AddRange(partnersTouched.Select(PartnerCache.PartnerTag));
        if (partnersTouched.Count > 0)
        {
            tags.Add(PartnerCache.KeysTag);
        }

        await cache.InvalidateAsync([.. tags]);
    }

    private async Task<List<string>> SeedPartnersAsync(
        IntegrationDbContext db, IConnectorCatalog catalog, ISecretProtector protector, SeedOptions options, DateTime now, CancellationToken cancellationToken)
    {
        var touched = new List<string>();
        foreach (var entry in options.Partners)
        {
            var connector = catalog.Find(entry.ConnectorId);
            if (connector is null
                || entry.AllowedEvents.Any(e => !connector.InboundEvents.Contains(e, StringComparer.Ordinal))
                || entry.AllowedQueries.Any(q => !connector.InboundQueries.Contains(q, StringComparer.Ordinal)))
            {
                SeedSkipped(logger, entry.Id, $"partner: connector '{entry.ConnectorId}' is missing or does not accept its events and queries");
                continue;
            }

            if (!await db.Partners.AnyAsync(p => p.Id == entry.Id, cancellationToken))
            {
                var created = Partner.Create(entry.Id, connector.Id, entry.Name, entry.AllowedEvents, entry.AllowedQueries, [], entry.RateLimitPerMinute, now, Actor.System);
                if (created.IsFailure)
                {
                    SeedSkipped(logger, entry.Id, string.Join("; ", created.Errors.Select(e => e.Message)));
                    continue;
                }

                created.Value.SetEnabled(entry.Enabled, now, Actor.System);
                db.Partners.Add(created.Value);
                touched.Add(entry.Id);
                PartnerSeeded(logger, entry.Id, connector.Id);
            }

            foreach (var (keyId, secret) in entry.Keys)
            {
                if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrEmpty(secret) || await db.PartnerKeys.AnyAsync(k => k.KeyId == keyId, cancellationToken))
                {
                    continue;
                }

                db.PartnerKeys.Add(PartnerKey.Create(keyId, entry.Id, protector.Protect(secret), now, null));
                touched.Add(entry.Id);
                PartnerKeySeeded(logger, entry.Id, keyId);
            }
        }

        return touched.Distinct(StringComparer.Ordinal).ToList();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Seeded connection {IntegrationConnection} (connector {IntegrationConnector})")]
    private static partial void ConnectionSeeded(ILogger logger, string integrationConnection, string integrationConnector);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Seeded secret {SecretName} of connection {IntegrationConnection}")]
    private static partial void SecretSeeded(ILogger logger, string integrationConnection, string secretName);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Seeded binding {IntegrationCapability} -> {IntegrationConnection}")]
    private static partial void BindingSeeded(ILogger logger, string integrationCapability, string integrationConnection);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Seeded partner {IntegrationPartner} (connector {IntegrationConnector})")]
    private static partial void PartnerSeeded(ILogger logger, string integrationPartner, string integrationConnector);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "Seeded key {PartnerKeyId} of partner {IntegrationPartner}")]
    private static partial void PartnerKeySeeded(ILogger logger, string integrationPartner, string partnerKeyId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Integration:Seed entry {SeedEntry} skipped: {Reason}")]
    private static partial void SeedSkipped(ILogger logger, string seedEntry, string reason);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Integration:Seed could not be applied; the next start tries again")]
    private static partial void SeedFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Integration:Seed: another instance seeded first")]
    private static partial void SeedRace(ILogger logger, Exception exception);
}
