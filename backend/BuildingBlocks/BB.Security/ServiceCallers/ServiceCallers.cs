using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace BB.Security.ServiceCallers;

/// <summary>Names shared by Identity's service tokens and the services that accept them (docs/plans/INTEGRATION-PLAN.md §5.1).</summary>
public static class ServiceCallerDefaults
{
    /// <summary>
    /// The authentication scheme of service tokens: JWT bearer with the receiving service's own audience
    /// (<c>Authentication:ServiceAudience</c>, e.g. <c>sales</c>). A user token (audience <c>company-api</c>) fails it.
    /// </summary>
    public const string AuthenticationScheme = "ServiceBearer";

    /// <summary>The claim that marks a service token, and its value.</summary>
    public const string TokenUseClaim = "token_use";

    public const string ServiceTokenUse = "service";

    /// <summary>The calling deployable (the machine client), e.g. <c>sales-api</c>.</summary>
    public const string ClientIdClaim = "client_id";
}

/// <summary>
/// Only a <b>service</b> token (<c>token_use = service</c>) with <paramref name="scope"/> may call the endpoint or gRPC
/// service: user tokens are refused, whatever their permissions (docs/plans/INTEGRATION-PLAN.md §5.1). Usable as an attribute
/// on a gRPC service class, or through <see cref="ServiceCallerExtensions.RequireServiceCaller{TBuilder}"/>. It is what
/// <c>VerifyEveryEndpointRequiresAPermission()</c> accepts in place of a permission.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequireServiceCallerAttribute : AuthorizeAttribute, IAuthorizationRequirementData
{
    public RequireServiceCallerAttribute(string scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        Scope = scope;
        AuthenticationSchemes = ServiceCallerDefaults.AuthenticationScheme;
        _requirements = [new ServiceCallerRequirement(scope)];
    }

    private readonly IAuthorizationRequirement[] _requirements;

    public string Scope { get; }

    /// <summary>The same requirement instance every time (an enumerator would make a new one per enumeration).</summary>
    public IEnumerable<IAuthorizationRequirement> GetRequirements() => _requirements;
}

public sealed class ServiceCallerRequirement(string scope) : IAuthorizationRequirement
{
    public string Scope { get; } = scope;

    public override string ToString() => $"Service caller with scope {Scope}";
}

/// <summary>Succeeds for a service token carrying the scope. Scopes may come space-separated or as several claims.</summary>
internal sealed class ServiceCallerAuthorizationHandler : AuthorizationHandler<ServiceCallerRequirement>
{
    private static readonly string[] ScopeClaims = ["scope", "scp"];

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ServiceCallerRequirement requirement)
    {
        if (IsServiceCaller(context.User) && HasScope(context.User, requirement.Scope))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    internal static bool IsServiceCaller(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true
        && user.HasClaim(ServiceCallerDefaults.TokenUseClaim, ServiceCallerDefaults.ServiceTokenUse);

    internal static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.Claims
            .Where(claim => ScopeClaims.Contains(claim.Type, StringComparer.Ordinal))
            .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.Ordinal);
}
