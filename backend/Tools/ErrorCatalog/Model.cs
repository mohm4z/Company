using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ErrorCatalog;

/// <summary>
/// <c>backend/error-catalogs.json</c>: the registered owners (Constitution Article 5) and, once it exists, the path of
/// each owner's catalog relative to <c>backend/</c>. The tool finds catalogs only through this file, never by scanning
/// the disk, so a misplaced catalog is an error (docs/plans/ERROR-HANDLING-PLAN.md §4.3).
/// </summary>
public sealed class Registry
{
    public List<RegistryOwner> Owners { get; set; } = [];
}

public sealed class RegistryOwner
{
    /// <summary>The 3-letter owner code (<c>SAL</c>).</summary>
    public string Code { get; set; } = "";

    /// <summary>Who owns the code (<c>Sales</c>, <c>Platform building blocks</c>).</summary>
    public string Description { get; set; } = "";

    /// <summary>The catalog's path relative to <c>backend/</c>, forward slashes; null until the owner has a catalog.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Catalog { get; set; }
}

/// <summary>One owner's <c>error-catalog.json</c> (plan §4.1): the single source of truth for its codes.</summary>
public sealed class Catalog
{
    /// <summary>The registered owner code.</summary>
    public string Owner { get; set; } = "";

    /// <summary>PascalCase owner name: the key of the owner in the generated TypeScript <c>ErrorCodes</c>.</summary>
    public string OwnerName { get; set; } = "";

    /// <summary>Namespace of the generated C# class.</summary>
    public string Namespace { get; set; } = "";

    /// <summary>Name of the generated C# class (<c>SalesErrorCodes</c>).</summary>
    public string ClassName { get; set; } = "";

    public List<CatalogEntry> Codes { get; set; } = [];
}

public sealed class CatalogEntry
{
    public string Code { get; set; } = "";

    public string Name { get; set; } = "";

    public string Kind { get; set; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Field { get; set; }

    public CatalogMessage Message { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Params { get; set; }

    public string State { get; set; } = EntryStates.Active;

    [JsonIgnore]
    public bool IsActive => State == EntryStates.Active;

    [JsonIgnore]
    public IReadOnlyList<string> ParamNames => Params ?? [];
}

public sealed class CatalogMessage
{
    public string En { get; set; } = "";

    public string Ar { get; set; } = "";
}

public static class EntryStates
{
    public const string Active = "active";
    public const string Retired = "retired";
}

/// <summary>The one JSON format of the registry and the catalogs: camelCase, two-space indent, LF, Arabic unescaped.</summary>
public static class CatalogJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";

    public static T Deserialize<T>(string json, string path) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new CatalogException($"{path} is empty.");
}

/// <summary>A problem with the registry or a catalog the tool cannot work around (bad JSON, unknown owner, …).</summary>
public sealed class CatalogException(string message) : Exception(message);
