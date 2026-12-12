using System.Text.Json;
using AuthZ.Application.IntegrationEventHandlers;
using AuthZ.Contracts;
using AuthZ.Contracts.Events;
using AuthZ.Infrastructure.Persistence;
using BB.Messaging;
using BB.Messaging.Inbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AuthZ.Infrastructure.Messaging.Consumers;

/// <summary>
/// Reads the services' permission manifests (<c>authz.permission-manifests.v1</c>) and hands each one to
/// <see cref="PermissionsManifestReceivedHandler"/>. An invalid manifest is logged and skipped (never retried: it would
/// block the partition), so one service's mistake cannot stop the others' catalogs.
/// </summary>
internal sealed class PermissionManifestsConsumer(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    TimeProvider timeProvider,
    ILogger<PermissionManifestsConsumer> logger)
    : KafkaInboxConsumer<AuthZDbContext>(scopeFactory, options, timeProvider, logger)
{
    protected override string Topic => Topics.PermissionManifests;

    protected override async Task<InboxHandling> HandleAsync(string eventType, string payload, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (eventType != nameof(PermissionsManifest))
        {
            return false;
        }

        var manifest = JsonSerializer.Deserialize<PermissionsManifest>(payload, MessageHeaders.JsonOptions)
            ?? throw new JsonException("Empty PermissionsManifest payload.");
        var result = await services.GetRequiredService<PermissionsManifestReceivedHandler>().HandleAsync(manifest, cancellationToken);
        if (result.IsFailure)
        {
            logger.LogError("Rejected the permissions manifest of {Service} (version {Version}): {Errors}",
                manifest.Service, manifest.Version, string.Join(" ", result.Errors.Select(e => e.Message)));
        }
        else
        {
            logger.LogInformation("Permissions manifest of {Service} (version {Version}, {Count} permissions): {Outcome}",
                manifest.Service, manifest.Version, manifest.Permissions?.Count ?? 0, result.Value);
        }

        return true;
    }
}
