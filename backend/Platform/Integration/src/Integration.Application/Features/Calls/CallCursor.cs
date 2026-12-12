using System.Buffers.Text;
using System.Text.Json;

namespace Integration.Application.Features.Calls;

/// <summary>Position in the calls log (newest first): the last row's time and id. Opaque base64url for clients.</summary>
public sealed record CallCursor(DateTime AtUtc, Guid CallId)
{
    public string Encode() => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Wire(AtUtc.Ticks, CallId)));

    /// <returns>Null when <paramref name="value"/> is not a cursor this service issued.</returns>
    public static CallCursor? TryDecode(string value)
    {
        try
        {
            var wire = JsonSerializer.Deserialize<Wire>(Base64Url.DecodeFromChars(value));
            return wire is { T: > 0, I: { } id } && id != Guid.Empty ? new CallCursor(new DateTime(wire.T, DateTimeKind.Utc), id) : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record Wire(long T, Guid? I);
}
