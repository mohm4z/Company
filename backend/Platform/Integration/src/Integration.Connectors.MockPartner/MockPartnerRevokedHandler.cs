using System.Globalization;
using System.Text.Json;
using Google.Protobuf.WellKnownTypes;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Handlers;
using Integration.Contracts.Operations;
using Integration.Contracts.V1;

namespace Integration.Connectors.MockPartner;

/// <summary>
/// The mock partner's webhook <c>party-verification.revoked</c> (docs/plans/INTEGRATION-PLAN.md §9, §16 flow 3), mapped to the
/// capability's <see cref="PartyVerificationRevoked"/>. The partner's JSON:
/// <code>{ "taxNumber": "300123456700003", "reason": "deregistered", "occurredAt": "2026-12-12T08:00:00Z" }</code>
/// <c>taxNumber</c> is required (3-30 letters, digits or '-', normalised to upper case without spaces); <c>reason</c>
/// is optional ("revoked"); <c>occurredAt</c> is optional (the time it was received). Anything else is refused: the
/// message becomes Failed for an operator to look at.
/// </summary>
internal sealed class MockPartnerRevokedHandler : IInboundEventHandler
{
    private const int ReasonMaxLength = 200;

    public Task<InboundMapResult> MapAsync(string eventType, ReadOnlyMemory<byte> body, ConnectorContext context, CancellationToken cancellationToken)
    {
        if (eventType != MockPartnerConnector.RevokedEvent)
        {
            return Task.FromResult(InboundMapResult.Failure($"Unexpected event type '{eventType}'."));
        }

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(body);
            root = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            return Task.FromResult(InboundMapResult.Failure("The body is not JSON: " + exception.Message));
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return Task.FromResult(InboundMapResult.Failure("The body must be a JSON object."));
        }

        var taxNumber = Text(root, "taxNumber")?.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (taxNumber is not { Length: >= 3 and <= 30 } || !taxNumber.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return Task.FromResult(InboundMapResult.Failure("'taxNumber' is missing or not 3-30 letters, digits or '-'."));
        }

        var occurredAt = DateTimeOffset.UtcNow;
        if (Text(root, "occurredAt") is { } at
            && !DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out occurredAt))
        {
            return Task.FromResult(InboundMapResult.Failure("'occurredAt' is not an ISO 8601 time."));
        }

        var reason = Text(root, "reason") is { Length: > 0 } given ? given[..Math.Min(given.Length, ReasonMaxLength)] : "revoked";
        return Task.FromResult(InboundMapResult.Success(
            IntegrationCapabilities.PartyVerification,
            new PartyVerificationRevoked { TaxNumber = taxNumber, Reason = reason, OccurredAt = Timestamp.FromDateTimeOffset(occurredAt) }));
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
}
