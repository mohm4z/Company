using System.Globalization;

namespace ErrorCatalog;

/// <summary>
/// The commands of the tool (docs/plans/ERROR-HANDLING-PLAN.md §4.3). Every command that changes a catalog validates the
/// whole workspace first, writes nothing when it is invalid, and regenerates every generated file afterwards.
/// </summary>
public static class Commands
{
    public const string Usage = """
        Error catalog tool (docs/plans/ERROR-HANDLING-PLAN.md §4). Run from the repository root:
          dotnet run --project backend/Tools/ErrorCatalog -- <command> [options]

        Commands:
          add      --owner SAL --category BUS --name Customer.Email.Taken --kind Conflict [--field Email]
                   --en "English message" --ar "Arabic message" [--params max,min]
                   Allocates the next number of the owner and category, adds the code, regenerates.
                   --params defaults to the placeholders ({max}) of the English message.
          retire   --code BUS-SAL-0001
                   Marks the code retired: it stays in the catalog and its number is never given again.
          init     --owner SAL --owner-name Sales --catalog Services/Sales/src/Sales.Domain/Errors/error-catalog.json
                   --namespace Sales.Domain.Errors --class SalesErrorCodes
                   Creates the empty catalog of an owner already listed in backend/error-catalogs.json.
          generate Writes every generated file (C#, TypeScript, message bundles, docs/reference/ERROR-CATALOG.md).
          check    Fails when a catalog is invalid or a generated file is stale (what the tests check).

        Every command takes --backend <path of backend/> (default: found from the current folder).
        """;

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.Ordinal)
    {
        ["add"] = ["owner", "category", "name", "kind", "field", "en", "ar", "params"],
        ["retire"] = ["code"],
        ["init"] = ["owner", "owner-name", "catalog", "namespace", "class"],
        ["generate"] = [],
        ["check"] = [],
    };

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        try
        {
            var command = args[0];
            if (!Allowed.TryGetValue(command, out var allowed))
            {
                throw new CatalogException($"Unknown command '{command}'.\n\n{Usage}");
            }

            var options = Options.Parse(args.Skip(1).ToArray(), [.. allowed, "backend"]);
            var backend = options.Optional("backend") is { } root
                ? Path.GetFullPath(root)
                : Workspace.FindBackendRoot(Directory.GetCurrentDirectory());
            return command switch
            {
                "add" => Add(backend, options, output, error),
                "retire" => Retire(backend, options, output, error),
                "init" => Init(backend, options, output, error),
                "generate" => Generate(backend, output, error),
                "check" => Check(backend, output, error),
                _ => throw new CatalogException($"Unknown command '{command}'."),
            };
        }
        catch (CatalogException e)
        {
            error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int Add(string backend, Options options, TextWriter output, TextWriter error)
    {
        var workspace = Workspace.Load(backend);
        var owner = options.Required("owner");
        var category = options.Required("category");
        var catalog = workspace.CatalogOf(workspace.FindOwner(owner).Code);
        if (Rules.FindCategory(category) is null)
        {
            throw new CatalogException($"Unknown category '{category}': one of {string.Join(", ", Rules.Categories.Select(c => c.Code))}.");
        }

        var english = options.Required("en");
        var parameters = options.Optional("params") is { } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : Validator.Placeholder().Matches(english).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

        var entry = new CatalogEntry
        {
            Code = NextCode(catalog, category, owner),
            Name = options.Required("name"),
            Kind = options.Required("kind"),
            Field = options.Optional("field"),
            Message = new CatalogMessage { En = english, Ar = options.Required("ar") },
            Params = parameters.Count == 0 ? null : parameters,
            State = EntryStates.Active,
        };

        catalog.Codes.Add(entry);
        if (!IsValid(workspace, error))
        {
            return 1;
        }

        workspace.SaveCatalog(owner);
        Generator.Write(workspace);
        output.WriteLine($"{entry.Code} {entry.Name}");
        return 0;
    }

    /// <summary>One more than the highest number the owner ever used in the category, retired codes included (plan D4).</summary>
    public static string NextCode(Catalog catalog, string category, string owner)
    {
        var prefix = $"{category}-{owner}-";
        var highest = catalog.Codes
            .Where(e => e.Code.StartsWith(prefix, StringComparison.Ordinal))
            .Select(e => int.TryParse(e.Code.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max();
        if (highest >= 9999)
        {
            throw new CatalogException($"{prefix}: every number up to 9999 is used.");
        }

        return prefix + (highest + 1).ToString("D4", CultureInfo.InvariantCulture);
    }

    private static int Retire(string backend, Options options, TextWriter output, TextWriter error)
    {
        var workspace = Workspace.Load(backend);
        var code = options.Required("code");
        var match = Validator.CodeFormat().Match(code);
        if (!match.Success)
        {
            throw new CatalogException($"'{code}' is not an error code.");
        }

        var owner = match.Groups[2].Value;
        var entry = workspace.CatalogOf(workspace.FindOwner(owner).Code).Codes.FirstOrDefault(e => e.Code == code)
            ?? throw new CatalogException($"{code} is not in {owner}'s catalog.");
        if (!entry.IsActive)
        {
            throw new CatalogException($"{code} is already retired.");
        }

        entry.State = EntryStates.Retired;
        if (!IsValid(workspace, error))
        {
            return 1;
        }

        workspace.SaveCatalog(owner);
        Generator.Write(workspace);
        output.WriteLine($"{code} retired; its number is never given again.");
        return 0;
    }

    private static int Init(string backend, Options options, TextWriter output, TextWriter error)
    {
        var workspace = Workspace.Load(backend);
        var owner = workspace.FindOwner(options.Required("owner"));
        if (owner.Catalog is not null)
        {
            throw new CatalogException($"{owner.Code} already has a catalog: {owner.Catalog}.");
        }

        var path = options.Required("catalog").Replace('\\', '/');
        var full = Path.Combine(backend, path);
        if (File.Exists(full))
        {
            throw new CatalogException($"{path} already exists.");
        }

        owner.Catalog = path;
        var catalog = new Catalog
        {
            Owner = owner.Code,
            OwnerName = options.Required("owner-name"),
            Namespace = options.Required("namespace"),
            ClassName = options.Required("class"),
        };
        workspace.AddCatalog(owner.Code, catalog);
        if (!IsValid(workspace, error))
        {
            return 1;
        }

        workspace.SaveCatalog(owner.Code);
        workspace.SaveRegistry();
        Generator.Write(workspace);
        output.WriteLine($"{owner.Code}: empty catalog {path} created and registered.");
        return 0;
    }

    private static int Generate(string backend, TextWriter output, TextWriter error)
    {
        var workspace = Workspace.Load(backend);
        if (!IsValid(workspace, error))
        {
            return 1;
        }

        var written = Generator.Write(workspace);
        output.WriteLine(written.Count == 0 ? "Every generated file is current." : $"Written: {string.Join(", ", written)}");
        return 0;
    }

    private static int Check(string backend, TextWriter output, TextWriter error)
    {
        var workspace = Workspace.Load(backend);
        if (!IsValid(workspace, error))
        {
            return 1;
        }

        var stale = Generator.Stale(workspace);
        if (stale.Count > 0)
        {
            error.WriteLine($"Stale generated files (run `{Generator.Regenerate}`): {string.Join(", ", stale)}");
            return 1;
        }

        output.WriteLine("Catalogs valid, generated files current.");
        return 0;
    }

    private static bool IsValid(Workspace workspace, TextWriter error)
    {
        var problems = Validator.Validate(workspace);
        foreach (var problem in problems)
        {
            error.WriteLine(problem);
        }

        return problems.Count == 0;
    }

    /// <summary><c>--name value</c> pairs; an unknown option, one given twice or one without a value is an error.</summary>
    private sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public static Options Parse(string[] args, IReadOnlyCollection<string> allowed)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i += 2)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                {
                    throw new CatalogException($"Expected '--option value' at '{args[i]}'.");
                }

                var name = args[i][2..];
                if (!allowed.Contains(name))
                {
                    throw new CatalogException($"Unknown option --{name}; this command takes {string.Join(", ", allowed.Select(a => "--" + a))}.");
                }

                if (!options._values.TryAdd(name, args[i + 1]))
                {
                    throw new CatalogException($"Option --{name} is given twice.");
                }
            }

            return options;
        }

        public string Required(string name) =>
            Optional(name) is { Length: > 0 } value ? value : throw new CatalogException($"Option --{name} is required.");

        public string? Optional(string name) => _values.TryGetValue(name, out var value) ? value : null;
    }
}
