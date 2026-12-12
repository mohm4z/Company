using Integration.Api.Http;
using Integration.Api.Permissions;
using Integration.Application.Features.Secrets.Commands.ReEncryptSecrets;
using Platform.Authorization.Client.Enforcement;

namespace Integration.Api.Endpoints.Secrets;

/// <summary>Master key rotation (docs/plans/INTEGRATION-PLAN.md D16, §10).</summary>
public static class SecretEndpoints
{
    public static IEndpointRouteBuilder MapSecretEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/integration/secrets").WithTags("Secrets")
            .MapPost("/re-encrypt", async (ReEncryptSecretsCommandHandler handler, CancellationToken ct) => TypedResults.Ok(await handler.Handle(ct)))
            .WithName("ReEncryptSecrets")
            .WithSummary("Re-encrypt every secret with the active key")
            .WithDescription("After a new active key was added to Integration:Secrets:Keys: re-encrypts every connection secret and partner "
                + "key still under an older key, in one transaction. Remove the old key once this reports none left.")
            .WithRequiredIdempotencyKey()
            .Produces<ReEncryptSecretsResult>()
            .RequirePermission(IntegrationPermissions.ManageSecrets);
        return app;
    }
}
