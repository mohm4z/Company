using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;

namespace Notification.Api.Hubs;

/// <summary>
/// Browsers cannot send an <c>Authorization</c> header on a WebSocket, so SignalR clients put the access token in the
/// <c>access_token</c> query parameter. It is read <b>only</b> for requests under <c>/hubs/</c> (docs/plans/CACHING-REALTIME-PLAN.md
/// §10) and only when no header token is present; everywhere else a query-string token is ignored. BB.Observability's
/// request log writes the path only, never the query string.
/// </summary>
internal sealed class HubAccessTokenFromQuery : IPostConfigureOptions<JwtBearerOptions>
{
    public const string HubsPath = "/hubs";
    public const string QueryParameter = "access_token";

    public void PostConfigure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        options.Events ??= new JwtBearerEvents();
        var previous = options.Events.OnMessageReceived;
        options.Events.OnMessageReceived = async context =>
        {
            await previous(context);
            if (string.IsNullOrEmpty(context.Token)
                && string.IsNullOrEmpty(context.Request.Headers.Authorization)
                && context.HttpContext.Request.Path.StartsWithSegments(HubsPath, StringComparison.OrdinalIgnoreCase)
                && context.Request.Query.TryGetValue(QueryParameter, out var token)
                && !string.IsNullOrEmpty(token))
            {
                context.Token = token;
            }
        };
    }
}
