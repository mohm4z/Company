namespace ErrorCatalog;

/// <summary>
/// The registry and every registered catalog, loaded from one checkout. Paths: <see cref="BackendRoot"/> holds
/// <c>Company.sln</c> and <c>error-catalogs.json</c>; generated frontend and docs files are under <see cref="RepoRoot"/>.
/// </summary>
public sealed class Workspace
{
    public const string RegistryFileName = "error-catalogs.json";
    public const string CatalogFileName = "error-catalog.json";

    /// <summary>The generated TypeScript and message bundles, relative to the repository root.</summary>
    public const string FrontendErrorsFolder = "frontend/src/shared/api/generated/errors";

    /// <summary>The generated reference page, relative to the repository root.</summary>
    public const string ReferencePage = "docs/reference/ERROR-CATALOG.md";

    private Workspace(string backendRoot, Registry registry, IReadOnlyDictionary<string, Catalog> catalogs)
    {
        BackendRoot = backendRoot;
        Registry = registry;
        Catalogs = catalogs;
    }

    public string BackendRoot { get; }

    public string RepoRoot => Path.GetFullPath(Path.Combine(BackendRoot, ".."));

    public Registry Registry { get; }

    /// <summary>Owner code → catalog, for every owner whose registry entry names a catalog.</summary>
    public IReadOnlyDictionary<string, Catalog> Catalogs { get; }

    /// <summary>The owners that have a catalog, in registry order.</summary>
    public IEnumerable<(RegistryOwner Owner, Catalog Catalog)> OwnersWithCatalogs =>
        Registry.Owners.Where(o => o.Catalog is not null && Catalogs.ContainsKey(o.Code)).Select(o => (o, Catalogs[o.Code]));

    public static Workspace Load(string backendRoot)
    {
        var registryPath = Path.Combine(backendRoot, RegistryFileName);
        if (!File.Exists(registryPath))
        {
            throw new CatalogException($"{registryPath} not found.");
        }

        var registry = Read<Registry>(registryPath);
        var catalogs = new Dictionary<string, Catalog>(StringComparer.Ordinal);
        foreach (var owner in registry.Owners.Where(o => o.Catalog is not null))
        {
            var path = Path.Combine(backendRoot, owner.Catalog!);
            if (!File.Exists(path))
            {
                throw new CatalogException($"{RegistryFileName} names {owner.Catalog} for {owner.Code}, but the file does not exist.");
            }

            if (!catalogs.TryAdd(owner.Code, Read<Catalog>(path)))
            {
                throw new CatalogException($"{RegistryFileName} lists owner {owner.Code} twice.");
            }
        }

        return new Workspace(backendRoot, registry, catalogs);
    }

    /// <summary>Finds <c>backend/</c> from <paramref name="start"/>: itself or a parent holding <c>Company.sln</c>, or a parent's <c>backend/</c>.</summary>
    public static string FindBackendRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Company.sln")))
            {
                return directory.FullName;
            }

            var backend = Path.Combine(directory.FullName, "backend");
            if (File.Exists(Path.Combine(backend, "Company.sln")))
            {
                return backend;
            }
        }

        throw new CatalogException($"No Company.sln found from {start}; pass --backend <path of backend/>.");
    }

    public RegistryOwner FindOwner(string code) =>
        Registry.Owners.FirstOrDefault(o => o.Code == code)
        ?? throw new CatalogException($"Owner {code} is not registered in {RegistryFileName} (Constitution Article 5 lists the owners).");

    public Catalog CatalogOf(string ownerCode) =>
        Catalogs.TryGetValue(ownerCode, out var catalog)
            ? catalog
            : throw new CatalogException($"Owner {ownerCode} has no catalog yet; create it with the init command.");

    public string CatalogPath(string ownerCode) => Path.Combine(BackendRoot, FindOwner(ownerCode).Catalog!);

    public void SaveRegistry() => Write(Path.Combine(BackendRoot, RegistryFileName), CatalogJson.Serialize(Registry));

    public void SaveCatalog(string ownerCode)
    {
        var catalog = CatalogOf(ownerCode);
        catalog.Codes.Sort((a, b) => string.CompareOrdinal(a.Code, b.Code));
        Write(CatalogPath(ownerCode), CatalogJson.Serialize(catalog));
    }

    /// <summary>Adds a new owner's empty catalog to the workspace (the init command).</summary>
    public void AddCatalog(string ownerCode, Catalog catalog) => ((Dictionary<string, Catalog>)Catalogs).Add(ownerCode, catalog);

    /// <summary>Writes UTF-8 without a byte order mark, creating the folder; the content already uses LF.</summary>
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static T Read<T>(string path)
    {
        try
        {
            return CatalogJson.Deserialize<T>(File.ReadAllText(path), path);
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new CatalogException($"{path} is not valid: {e.Message}");
        }
    }
}
