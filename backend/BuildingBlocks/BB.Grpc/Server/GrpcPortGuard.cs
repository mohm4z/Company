using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace BB.Grpc.Server;

/// <summary>
/// Keeps the two ports apart (docs/plans/INTEGRATION-PLAN.md D24): on the gRPC port only gRPC requests are answered (REST,
/// health, metrics and Swagger answer 404 there), and a gRPC request on any other port gets 404. The first middleware,
/// before routing and authentication. In-memory test servers have no local port and are not checked.
/// </summary>
internal sealed class GrpcPortGuard(GrpcServerOptions options) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            var port = context.Connection.LocalPort;
            var isGrpc = context.Request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true;
            if (port > 0 && isGrpc != (port == options.Port))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await nextMiddleware(context);
        });
        next(app);
    };
}
