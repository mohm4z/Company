namespace ErrorCatalog.Tests;

/// <summary>A throwaway checkout (<c>backend/</c> with a registry, plus the repository root) for one test.</summary>
internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace(string registryJson = DefaultRegistry)
    {
        Root = Path.Combine(Path.GetTempPath(), "error-catalog-tests", Guid.NewGuid().ToString("N"));
        Backend = Path.Combine(Root, "backend");
        Directory.CreateDirectory(Backend);
        File.WriteAllText(Path.Combine(Backend, "Company.sln"), "");
        File.WriteAllText(Path.Combine(Backend, Workspace.RegistryFileName), registryJson);
    }

    public const string DefaultRegistry = """
        {
          "owners": [
            { "code": "PLT", "description": "Platform building blocks" },
            { "code": "SAL", "description": "Sales" }
          ]
        }
        """;

    public const string SalesCatalog = "Services/Sales/src/Sales.Domain/Errors/error-catalog.json";

    public string Root { get; }

    public string Backend { get; }

    public StringWriter Output { get; } = new();

    public StringWriter Error { get; } = new();

    public int Run(params string[] args) => Commands.Run([.. args, "--backend", Backend], Output, Error);

    /// <summary>Creates the Sales catalog through the tool.</summary>
    public void InitSales()
    {
        var exit = Run("init", "--owner", "SAL", "--owner-name", "Sales", "--catalog", SalesCatalog,
            "--namespace", "Sales.Domain.Errors", "--class", "SalesErrorCodes");
        Assert.True(exit == 0, Error.ToString());
    }

    /// <summary>Adds a Sales code with placeholder messages; <paramref name="extra"/> holds more options (<c>--field Email</c>).</summary>
    public string AddSales(string category, string name, string kind, params string[] extra) =>
        AddSalesWithMessages(category, name, kind, "Message.", "رسالة.", extra);

    public string AddSalesWithMessages(string category, string name, string kind, string en, string ar, params string[] extra)
    {
        var before = Output.ToString().Length;
        var exit = Run(["add", "--owner", "SAL", "--category", category, "--name", name, "--kind", kind, "--en", en, "--ar", ar, .. extra]);
        Assert.True(exit == 0, Error.ToString());
        return Output.ToString()[before..].Split(' ')[0];
    }

    public string Read(string pathFromRoot) => File.ReadAllText(Path.Combine(Root, pathFromRoot));

    public bool Exists(string pathFromRoot) => File.Exists(Path.Combine(Root, pathFromRoot));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder left behind does no harm.
        }
    }
}
