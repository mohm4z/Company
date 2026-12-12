using System.Security.Cryptography;
using System.Text;
using Workflow.Domain.Definitions.Model;

namespace Workflow.Domain.Definitions;

/// <summary>
/// The hash of a definition document (<c>DEFINITIONS.DOCUMENT_HASH</c>): the SHA-256 of its canonical JSON without
/// <c>layout</c>, in UTF-8, as 64 lower-case hexadecimal digits. Two documents have the same hash exactly when they
/// say the same thing: the layout, the sequence of the keys of a map, white space and the spelling of a number
/// (100000, 100000.0, 1e5) change nothing; any other difference changes the hash.
/// </summary>
public static class DefinitionHash
{
    /// <summary>The number of characters of a hash.</summary>
    public const int Length = 64;

    public static string Of(DefinitionDocument document) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DefinitionSerializer.SerializeWithoutLayout(document))));
}
