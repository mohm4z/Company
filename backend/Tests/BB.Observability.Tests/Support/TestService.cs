using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace BB.Observability.Tests.Support;

/// <summary>A small service built like the real ones (AddPlatformObservability + UsePlatformObservability) on a TestServer.</summary>
internal static class TestService
{
    public const string UserHeader = "X-Test-User";

    public static async Task<WebApplication> StartAsync(
        CapturingSink sink,
        IDictionary<string, string?>? settings = null,
        string serviceName = "sales",
        bool useTestServer = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        if (useTestServer)
        {
            builder.WebHost.UseTestServer();
        }
        else
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }

        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.AddPlatformObservability(serviceName, logger => logger.WriteTo.Sink(sink));

        var app = builder.Build();
        app.UsePlatformObservability();

        // Stands in for authentication: the signed-in user's claims, as the access token would give them.
        app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue(UserHeader, out var subject))
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("sub", subject.ToString()), new Claim("name", "Alice Example"), new Claim("email", "alice@example.com")],
                    authenticationType: "test"));
            }

            return next(context);
        });

        app.MapGet("/customers/{id}", (string id) => TypedResults.Ok(new { id }));
        app.MapGet("/fail", string () => throw new InvalidOperationException("boom"));
        app.MapPut("/lost-race", string () => throw new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("0 rows affected"));
        app.MapPost("/duplicate", string () => throw new Microsoft.EntityFrameworkCore.DbUpdateException("save failed", new InvalidOperationException("ORA-00001: unique constraint (SALES.UX_CUSTOMERS_EMAIL) violated")));
        app.MapGet("/orders/{id}/fail", string (string id) => throw new InvalidOperationException($"ORA-12541: no listener for order {id}"));
        // Like BB.Web's Result failures: 400 with field errors, 404, 409 problems.
        app.MapPost("/customers", () => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["Name"] = ["Required"] }));
        // A refusal with two catalog errors (BB.Web's Result.ToProblem() builds the same answer).
        app.MapPost("/refused", () => TypedResults.Problem(BB.Observability.Errors.ErrorProblems.Create(
        [
            BB.Domain.Errors.PlatformErrorCodes.Concurrency.VersionRequired.ToError(),
            BB.Domain.Errors.PlatformErrorCodes.Idempotency.KeyRequired.ToError(),
        ])));
        app.MapGet("/missing", () => TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found"));
        app.MapGet("/conflict", () => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict"));
        // Pipeline answers without a body (the status-code pages give them one) and requests that cannot be read.
        app.MapGet("/unauthorized", () => Results.Unauthorized());
        app.MapGet("/forbidden", () => Results.StatusCode(StatusCodes.Status403Forbidden));
        app.MapGet("/rate-limited", () => Results.StatusCode(StatusCodes.Status429TooManyRequests));
        app.MapGet("/empty-bad-request", () => Results.BadRequest());
        app.MapPost("/too-large", string () => throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge));
        app.MapPost("/body", (BodyRequest body) => TypedResults.Ok(body));
        app.MapGet("/slow", async (HttpContext context) =>
        {
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
            return TypedResults.Ok();
        });
        app.MapGet("/connect/authorize", () => TypedResults.Ok());
        app.MapGet("/health", () => TypedResults.Ok());
        app.MapGet("/health/ready", () => TypedResults.Ok());
        app.MapGet("/healthz", () => TypedResults.Ok());
        app.MapGet("/openapi/v1.json", () => TypedResults.Ok());

        await app.StartAsync();
        return app;
    }
}

/// <summary>A request body for the malformed-JSON test.</summary>
internal sealed record BodyRequest(string Name, int Quantity);
