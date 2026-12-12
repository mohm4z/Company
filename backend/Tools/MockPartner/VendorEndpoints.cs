using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace MockPartner;

/// <summary>
/// The "vendor API" the mockpartner connector calls (docs/plans/INTEGRATION-PLAN.md §16). <c>X-Api-Key</c> is required. Tax
/// numbers decide the registry's answer: ending <c>000</c> → not valid; <c>503</c> → HTTP 503; <c>999</c> → answers
/// after <see cref="MockPartnerOptions.SlowDelay"/> (a timeout for the caller); anything else → valid with a fake legal
/// name. <c>PUT /admin/mode</c> overrides all of it with "all 503" or "slow".
/// </summary>
internal static class VendorEndpoints
{
    public const string ApiKeyHeader = "X-Api-Key";

    public static void MapVendorEndpoints(this WebApplication app)
    {
        app.MapPost("/registry/verify", VerifyAsync);
        app.MapPut("/crm/customers/{externalRef}", UpsertCustomerAsync);
    }

    private static async Task<IResult> VerifyAsync(HttpContext http, VerifyRequest? request, MockPartnerState state, IOptions<MockPartnerOptions> options, CancellationToken ct)
    {
        state.Count("registry.verify");
        if (Refused(http, options.Value) is { } refused)
        {
            return refused;
        }

        if (await ModeAsync(state, options.Value, ct) is { } forced)
        {
            return forced;
        }

        var taxNumber = request?.TaxNumber?.Trim();
        if (string.IsNullOrEmpty(taxNumber))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "taxNumber is required.");
        }

        if (taxNumber.EndsWith("503", StringComparison.Ordinal))
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Registry unavailable (test number).");
        }

        if (taxNumber.EndsWith("999", StringComparison.Ordinal))
        {
            try
            {
                await Task.Delay(options.Value.SlowDelay, ct);
            }
            catch (OperationCanceledException)
            {
                // The caller gave up (its deadline): the counter shows that the slow call was really cancelled.
                state.Count("registry.verify.cancelled");
                throw;
            }
        }

        if (taxNumber.EndsWith("000", StringComparison.Ordinal))
        {
            return Results.Ok(new VerifyResponse(false, null, "not-found"));
        }

        var suffix = taxNumber.Length > 4 ? taxNumber[^4..] : taxNumber;
        return Results.Ok(new VerifyResponse(true, $"Mock Trading Company {suffix}", "active"));
    }

    private static async Task<IResult> UpsertCustomerAsync(
        HttpContext http, string externalRef, CrmCustomerRequest? request, MockPartnerState state, IOptions<MockPartnerOptions> options, CancellationToken ct)
    {
        state.Count("crm.upsert");
        if (Refused(http, options.Value) is { } refused)
        {
            return refused;
        }

        switch (state.Mode)
        {
            case PartnerMode.All503:
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Unavailable (mode all503).");
            case PartnerMode.Reject:
                return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Refused (mode reject).");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "name and email are required.");
        }

        if (request.TaxNumber?.EndsWith("503", StringComparison.Ordinal) == true)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "CRM unavailable (test number).");
        }

        // Idempotency-Key: a repeated key (a retry of a request whose answer was lost) gets the first answer and changes
        // nothing, so every request id has one effect however often it arrives.
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (key.Length > 0 && state.CrmReplies.TryGetValue(key, out var kept))
        {
            state.Count("crm.upsert.repeated");
            return Results.Ok(new CrmCustomerResponse(kept));
        }

        var record = state.Customers.AddOrUpdate(
            externalRef,
            _ => new CrmRecord(CrmId(externalRef), request.Name, request.Email, request.TaxNumber, 1, [request.Name]),
            (_, existing) => existing with
            {
                Name = request.Name,
                Email = request.Email,
                TaxNumber = request.TaxNumber,
                Upserts = existing.Upserts + 1,
                Names = [.. existing.Names, request.Name],
            });
        if (key.Length > 0)
        {
            state.CrmReplies[key] = record.CrmCustomerId;
            state.CrmKeys.AddOrUpdate(key, 1, (_, n) => n + 1);
        }

        state.Count("crm.upsert.applied");

        // Slow mode answers late AFTER the change was made: the caller times out although the CRM has the customer, the
        // case the Idempotency-Key is for.
        if (state.Mode == PartnerMode.Slow)
        {
            await Task.Delay(options.Value.SlowDelay, ct);
        }

        return Results.Ok(new CrmCustomerResponse(record.CrmCustomerId));
    }

    private static IResult? Refused(HttpContext http, MockPartnerOptions options)
    {
        var sent = http.Request.Headers[ApiKeyHeader].ToString();
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(options.ApiKey)) && sent.Length > 0
            ? null
            : Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Missing or wrong API key.");
    }

    private static async Task<IResult?> ModeAsync(MockPartnerState state, MockPartnerOptions options, CancellationToken ct)
    {
        switch (state.Mode)
        {
            case PartnerMode.All503:
                return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Unavailable (mode all503).");
            case PartnerMode.Slow:
                await Task.Delay(options.SlowDelay, ct);
                return null;
            default:
                return null;
        }
    }

    private static string CrmId(string externalRef) =>
        "CRM-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(externalRef)))[..12];
}

internal sealed record VerifyRequest(string? TaxNumber, string? CountryCode);

internal sealed record VerifyResponse(bool IsValid, string? LegalName, string? Status);

internal sealed record CrmCustomerRequest(string? Name, string? Email, string? TaxNumber, string? LegalName);

internal sealed record CrmCustomerResponse(string CrmCustomerId);
