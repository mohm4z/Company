using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BB.Application.Idempotency;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;

namespace BB.Web.Idempotency;

/// <summary>
/// <c>Idempotency-Key</c> on create endpoints (round-3 B-03). A client sends one key per submit and the same key when it
/// retries that submit (after a timeout, a lost connection). The first request with a key runs and its response is
/// kept for 24 h; a repeat gets that response back (header <c>Idempotent-Replayed: true</c>) and creates nothing.
/// <list type="bullet">
/// <item>The key is scoped to the user and the path: two users, or two paths, never share one.</item>
/// <item>The same key with a different request (body, route values) → 422.</item>
/// <item>The same key while the first request still runs → 409 with <c>Retry-After</c> and the code
/// <see cref="IdempotencyProblems.InProgressCode"/>: send the same request with the same key again after the delay
/// (a client must keep its key for that answer).</item>
/// <item>5xx and exceptions are not kept: a retry runs again. Everything else (201, 400, 409 …) is.</item>
/// <item>No header → the endpoint runs as before (the key is optional), unless the endpoint requires one
/// (<c>WithIdempotency(required: true)</c>, e.g. the job management API): then 400.</item>
/// </list>
/// Needs an <see cref="IIdempotencyStore"/> (BB.Infrastructure <c>AddIdempotencyStore&lt;TDbContext&gt;</c>).
/// </summary>
public static class IdempotencyEndpointExtensions
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotent-Replayed";

    /// <summary>A response bigger than this is not kept (a create answers with one resource).</summary>
    private const int MaxStoredBody = 64 * 1024;

    private const int MaxKeyLength = 128;

    /// <param name="required">
    /// True: a request without the header is refused with 400 (operator actions that must never run twice by accident).
    /// False (default): the key is optional.
    /// </param>
    public static TBuilder WithIdempotency<TBuilder>(this TBuilder builder, bool required = false)
        where TBuilder : IEndpointConventionBuilder => builder.WithIdempotency(required, atomic: false);

    /// <summary>Use the atomic variant for handlers that keep business writes and the replay record in one database.</summary>
    public static TBuilder WithIdempotency<TBuilder>(this TBuilder builder, bool required, bool atomic)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilterFactory((factory, next) =>
        {
            var requestValues = RequestValueIndexes(factory.MethodInfo, factory.ApplicationServices.GetService<IServiceProviderIsService>());
            return context => InvokeAsync(context, next, requestValues, required, atomic);
        });
        builder.WithMetadata(new ProducesResponseTypeMetadata(StatusCodes.Status422UnprocessableEntity, typeof(ProblemDetails), ["application/problem+json"]));
        builder.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = HeaderName,
                In = ParameterLocation.Header,
                Required = required,
                Description = (required ? "Required. " : string.Empty) + "One value per submit (a UUID), the same when that submit is retried. The first response is "
                    + "kept for 24 h and returned again for the same key (`Idempotent-Replayed: true`). 409 with code "
                    + "`idempotency.in-progress` and `Retry-After`: a request with this key is still running; send it again, with "
                    + "the same key, after that many seconds. 422 (`idempotency.key-reused`): the key was used with a different request.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, MaxLength = MaxKeyLength },
            });
            return Task.CompletedTask;
        });
        return builder;
    }

    /// <summary>The handler's parameters that carry the request (body, route, query), not services or the HttpContext.</summary>
    private static int[] RequestValueIndexes(MethodInfo method, IServiceProviderIsService? services) =>
        method.GetParameters()
            .Select((parameter, index) => (parameter, index))
            .Where(p => IsRequestValue(p.parameter, services))
            .Select(p => p.index)
            .ToArray();

    private static bool IsRequestValue(ParameterInfo parameter, IServiceProviderIsService? services)
    {
        var type = parameter.ParameterType;
        if (type == typeof(CancellationToken) || type == typeof(HttpContext) || type == typeof(HttpRequest)
            || type == typeof(HttpResponse) || type == typeof(ClaimsPrincipal))
        {
            return false;
        }

        if (parameter.GetCustomAttributes().Any(a => a is FromServicesAttribute or FromKeyedServicesAttribute))
        {
            return false;
        }

        return services?.IsService(type) != true;
    }

    private static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, int[] requestValues, bool required, bool atomic)
    {
        var http = context.HttpContext;
        if (!http.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            if (required)
            {
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Idempotency-Key is required.",
                    detail: $"Send one value of 1-{MaxKeyLength} visible ASCII characters per action, e.g. a UUID, and the same value when the action is retried.");
            }

            return await next(context);
        }

        var key = values.ToString();
        if (values.Count != 1 || !IsValidKey(key))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid Idempotency-Key.",
                detail: $"Send one value of 1-{MaxKeyLength} visible ASCII characters, e.g. a UUID.");
        }

        var store = http.RequestServices.GetRequiredService<IIdempotencyStore>();
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IdempotencyEndpointExtensions));
        var keyHash = KeyHash(http, key);
        var claim = await store.ClaimAsync(keyHash, Fingerprint(context, requestValues, key), http.RequestAborted);
        switch (claim.Status)
        {
            case IdempotencyClaimStatus.Completed:
                return new ReplayResult(claim.Response!);
            case IdempotencyClaimStatus.InProgress:
                return IdempotencyProblems.InProgress(http.Response);
            case IdempotencyClaimStatus.Mismatch:
                return IdempotencyProblems.KeyReused();
        }

        if (atomic)
        {
            var receipt = http.RequestServices.GetRequiredService<IAtomicIdempotency>();
            var claimedAt = claim.ClaimedAtUtc ?? throw new InvalidOperationException("The store did not return a claim identity.");
            return await ExecuteAtomicAsync(context, next, keyHash, receipt, claimedAt);
        }

        object? result;
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        try
        {
            result = await next(context);
            // Run the result into a buffer, so the response can be kept before it goes out.
            http.Response.Body = buffer;
            await ToResult(result).ExecuteAsync(http);
            await http.Response.BodyWriter.FlushAsync(http.RequestAborted);
        }
        catch
        {
            http.Response.Body = original;
            await ReleaseAsync(store, keyHash, logger);
            throw;
        }

        http.Response.Body = original;
        var status = http.Response.StatusCode;
        if (IsKept(status) && buffer.Length <= MaxStoredBody)
        {
            var response = new IdempotentResponse(status, http.Response.ContentType, http.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null, buffer.ToArray());
            try
            {
                await store.CompleteAsync(keyHash, response, CancellationToken.None);
            }
            catch (Exception exception)
            {
                // The request succeeded: answer it. A retry with the key may then run again (or wait for the claim to time out).
                logger.LogError(exception, "Could not keep the response of an Idempotency-Key request");
                await ReleaseAsync(store, keyHash, logger);
            }
        }
        else
        {
            await ReleaseAsync(store, keyHash, logger);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(original, http.RequestAborted);
        return Results.Empty;
    }

    private static async Task<IResult> ExecuteAtomicAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next,
        string keyHash, IAtomicIdempotency receipt, DateTime claimedAt)
    {
        var http = context.HttpContext;
        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        var complete = false;
        try
        {
            await using var transaction = await receipt.BeginAsync(keyHash, claimedAt, http.RequestAborted);
            if (transaction is null)
            {
                return IdempotencyProblems.InProgress(http.Response);
            }

            http.Response.Body = buffer;
            await ToResult(await next(context)).ExecuteAsync(http);
            await http.Response.BodyWriter.FlushAsync(http.RequestAborted);
            if (IsKept(http.Response.StatusCode))
            {
                var location = http.Response.Headers.Location.ToString();
                await transaction.CompleteAsync(new IdempotentResponse(http.Response.StatusCode, http.Response.ContentType,
                    location.Length > 0 ? location : null, buffer.ToArray()), http.RequestAborted);
                complete = true;
            }
        }
        finally
        {
            http.Response.Body = original;
            if (!complete)
            {
                await receipt.ReleaseAsync(keyHash, claimedAt, CancellationToken.None);
            }
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(original, http.RequestAborted);
        return Results.Empty;
    }

    private static IResult ToResult(object? result) => result switch
    {
        IResult value => value,
        null => Results.Empty,
        _ => Results.Json(result),
    };

    private static bool IsKept(int status) =>
        status is >= 200 and < 500 and not StatusCodes.Status408RequestTimeout and not StatusCodes.Status429TooManyRequests;

    private static async Task ReleaseAsync(IIdempotencyStore store, string keyHash, ILogger logger)
    {
        try
        {
            await store.ReleaseAsync(keyHash, CancellationToken.None);
        }
        catch (Exception exception)
        {
            // The claim then times out (IdempotencyOptions.InProgressTimeout) and a retry runs again.
            logger.LogWarning(exception, "Could not release an Idempotency-Key claim");
        }
    }

    private static bool IsValidKey(string key) =>
        key.Length is > 0 and <= MaxKeyLength && key.All(c => c is > ' ' and <= '~');

    /// <summary>User + method + path + key, hashed: the row's primary key, with no user data in it.</summary>
    private static string KeyHash(HttpContext http, string key)
    {
        var user = http.User.FindFirst("sub")?.Value ?? http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
        return Sha256($"{user}\n{http.Request.Method}\n{http.Request.PathBase}{http.Request.Path}\n{key}");
    }

    /// <summary>
    /// The request's values as the endpoint received them (body, route, query), hashed with the raw key in front. The key
    /// is never stored (only <see cref="KeyHash"/>), so a body that holds a password (create user) cannot be guessed back
    /// from the stored fingerprint.
    /// </summary>
    private static string Fingerprint(EndpointFilterInvocationContext context, int[] requestValues, string key)
    {
        var values = requestValues.Select(index => context.Arguments[index]).ToArray();
        return Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes(key + "\n"), .. JsonSerializer.SerializeToUtf8Bytes(values)]));
    }

    private static string Sha256(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>The kept response, as it was first sent.</summary>
    private sealed class ReplayResult(IdempotentResponse response) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var http = httpContext.Response;
            http.StatusCode = response.StatusCode;
            http.ContentType = response.ContentType;
            if (response.Location is not null)
            {
                http.Headers.Location = response.Location;
            }

            http.Headers[ReplayedHeaderName] = "true";
            http.ContentLength = response.Body.Length;
            await http.Body.WriteAsync(response.Body, httpContext.RequestAborted);
        }
    }
}

/// <summary>
/// The two answers of an <c>Idempotency-Key</c> that cannot run now, with stable problem codes (in <c>codes</c>, as
/// every BB.Web problem carries them), so a client can tell them from the endpoint's own 409 / 422.
/// </summary>
public static class IdempotencyProblems
{
    /// <summary>409: a request with the key is still running. Keep the key and send the request again after <c>Retry-After</c>.</summary>
    public const string InProgressCode = "idempotency.in-progress";

    /// <summary>422: the key was used with a different request. Use a new key for a new request.</summary>
    public const string KeyReusedCode = "idempotency.key-reused";

    /// <summary>Seconds of the in-progress answer's <c>Retry-After</c>.</summary>
    public const int RetryAfterSeconds = 1;

    /// <summary>409 <see cref="InProgressCode"/>; sets <c>Retry-After</c> on <paramref name="response"/>.</summary>
    public static ProblemHttpResult InProgress(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Problem(
            StatusCodes.Status409Conflict,
            "A request with this Idempotency-Key is still running.",
            "Send it again, with the same Idempotency-Key, after the Retry-After delay to get its response.",
            InProgressCode);
    }

    /// <summary>422 <see cref="KeyReusedCode"/>.</summary>
    public static ProblemHttpResult KeyReused() => Problem(
        StatusCodes.Status422UnprocessableEntity,
        "This Idempotency-Key was used with a different request.",
        "Use a new key for a new request.",
        KeyReusedCode);

    private static ProblemHttpResult Problem(int status, string title, string detail, string code) =>
        TypedResults.Problem(new ProblemDetails { Status = status, Title = title, Detail = detail, Extensions = { ["codes"] = new[] { code } } });
}
