using Identity.Api.OpenIdConnect;
using System.Text.Json;
using Identity.Application.Features.Users.Commands.EnsureAdministrator;
using Identity.Infrastructure.Clients;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Identity.Api.Seeding;

/// <summary>
/// Startup data: the first administrator (only while there is no user), the <c>web-bff</c> client and the machine
/// clients, kept in step with configuration on every start.
/// </summary>
public static partial class IdentitySeeder
{
    public static async Task SeedIdentityAsync(this IServiceProvider services, IdentityServerOptions options, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IdentitySeeder));

        await EnsureAdministratorAsync(scope.ServiceProvider, options.Seed, logger, cancellationToken);
        await UpsertWebBffClientAsync(scope.ServiceProvider, options.WebBffClient, cancellationToken);
        await SyncMachineClientsAsync(scope.ServiceProvider, options, logger, cancellationToken);
    }

    /// <summary>Marks the applications created from <c>Identity:MachineClients</c>, so the seed can remove stale ones.</summary>
    internal const string MachineClientProperty = "machine_client";

    /// <summary>
    /// Machine clients (docs/plans/INTEGRATION-PLAN.md §5.1): one confidential client per listed deployable, with the
    /// <c>client_credentials</c> grant, its scopes, the service token lifetime and up to two secrets. A machine client
    /// that is no longer configured is deleted, so removing it from the environment's settings revokes it.
    /// </summary>
    private static async Task SyncMachineClientsAsync(
        IServiceProvider services, IdentityServerOptions options, ILogger logger, CancellationToken cancellationToken)
    {
        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        var secondary = applications as ISecondaryClientSecrets
            ?? throw new InvalidOperationException("The OpenIddict application manager does not support a second client secret.");

        foreach (var client in options.MachineClients)
        {
            var secrets = client.Secrets.Where(s => !string.IsNullOrEmpty(s)).ToList();
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = client.ClientId,
                ClientSecret = secrets[0],
                ClientType = ClientTypes.Confidential,
                DisplayName = "Machine client " + client.ClientId,
                Permissions =
                {
                    Permissions.Endpoints.Token,
                    Permissions.GrantTypes.ClientCredentials,
                },
            };
            foreach (var scope in client.Scopes)
            {
                descriptor.Permissions.Add(Permissions.Prefixes.Scope + scope);
            }

            descriptor.SetAccessTokenLifetime(options.Tokens.ServiceTokenLifetime);
            descriptor.Properties[MachineClientProperty] = JsonSerializer.SerializeToElement(true);
            if (secrets.Count > 1)
            {
                descriptor.Properties[ISecondaryClientSecrets.PropertyName] =
                    JsonSerializer.SerializeToElement(await secondary.HashAsync(secrets[1], cancellationToken));
            }

            var existing = await applications.FindByClientIdAsync(client.ClientId, cancellationToken);
            if (existing is null)
            {
                await applications.CreateAsync(descriptor, cancellationToken);
                MachineClientCreated(logger, client.ClientId);
            }
            else
            {
                await applications.UpdateAsync(existing, descriptor, cancellationToken);
            }
        }

        var configured = options.MachineClients.Select(c => c.ClientId).ToHashSet(StringComparer.Ordinal);
        var stale = new List<object>();
        await foreach (var application in applications.ListAsync(count: null, offset: null, cancellationToken))
        {
            var properties = await applications.GetPropertiesAsync(application, cancellationToken);
            var clientId = await applications.GetClientIdAsync(application, cancellationToken);
            if (properties.ContainsKey(MachineClientProperty) && clientId is not null && !configured.Contains(clientId))
            {
                stale.Add(application);
            }
        }

        foreach (var application in stale)
        {
            var clientId = await applications.GetClientIdAsync(application, cancellationToken);
            await applications.DeleteAsync(application, cancellationToken);
            MachineClientDeleted(logger, clientId ?? "?");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created machine client {ClientId}")]
    private static partial void MachineClientCreated(ILogger logger, string clientId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Deleted machine client {ClientId}: no longer in Identity:MachineClients")]
    private static partial void MachineClientDeleted(ILogger logger, string clientId);

    private static async Task EnsureAdministratorAsync(
        IServiceProvider services, IdentityServerOptions.SeedSettings seed, ILogger logger, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(seed.Password))
        {
            return;
        }

        var handler = services.GetRequiredService<EnsureAdministratorCommandHandler>();
        var result = await handler.Handle(
            new EnsureAdministratorCommand(seed.UserName, seed.Email, seed.DisplayName, seed.Password), cancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                "Identity:Seed is invalid: " + string.Join(" ", result.Errors.Select(e => e.Message)));
        }

        if (result.Value is not null)
        {
            logger.LogWarning(
                "Created the first administrator '{UserName}'. The password must be changed at the first sign-in.", result.Value.UserName);
        }
    }

    private static async Task UpsertWebBffClientAsync(
        IServiceProvider services, IdentityServerOptions.WebBffClientSettings client, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(client.ClientSecret))
        {
            throw new InvalidOperationException("Identity:WebBffClient:ClientSecret is not configured.");
        }

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = IdentityServerOptions.WebBffClientSettings.ClientId,
            ClientSecret = client.ClientSecret,
            ClientType = ClientTypes.Confidential,
            ConsentType = ConsentTypes.Implicit,
            DisplayName = "Web BFF",
            Permissions =
            {
                Permissions.Endpoints.Authorization,
                Permissions.Endpoints.Token,
                Permissions.Endpoints.Revocation,
                Permissions.GrantTypes.AuthorizationCode,
                Permissions.GrantTypes.RefreshToken,
                Permissions.ResponseTypes.Code,
                Permissions.Scopes.Profile,
                Permissions.Scopes.Email,
                Permissions.Prefixes.Scope + TokenClaims.ApiScope,
            },
            Requirements = { Requirements.Features.ProofKeyForCodeExchange },
        };
        foreach (var uri in client.RedirectUris)
        {
            descriptor.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
        }

        foreach (var uri in client.PostLogoutRedirectUris)
        {
            descriptor.PostLogoutRedirectUris.Add(new Uri(uri, UriKind.Absolute));
        }

        var applications = services.GetRequiredService<IOpenIddictApplicationManager>();
        var existing = await applications.FindByClientIdAsync(descriptor.ClientId, cancellationToken);
        if (existing is null)
        {
            await applications.CreateAsync(descriptor, cancellationToken);
        }
        else
        {
            await applications.UpdateAsync(existing, descriptor, cancellationToken);
        }
    }
}
