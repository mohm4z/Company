using System.Text.RegularExpressions;
using BB.Observability.Errors;
using ErrorCatalog;

namespace Solution.ArchitectureTests;

/// <summary>
/// Constitution Article 5 (docs/plans/ERROR-HANDLING-PLAN.md §11): every error code comes from a registered, valid
/// catalog, the files generated from the catalogs are current, and the owner registry is the Constitution's.
/// </summary>
public sealed partial class ErrorCatalogTests
{
    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", ".git"];

    private static string ConstitutionPath =>
        Path.GetFullPath(Path.Combine(SourceTree.BackendRoot, "..", "docs", "knowledge-base", "00-CONSTITUTION.md"));

    /// <summary>A row of the owner table of Constitution 5.3: code, owner, catalog path.</summary>
    [GeneratedRegex(@"^\| `(?<code>[A-Z]{3})` \| (?<owner>[^|]+) \| `backend/(?<catalog>[^`]+)` \|$", RegexOptions.Multiline)]
    private static partial Regex OwnerRow();

    [Fact]
    public void Catalogs_are_valid()
    {
        var problems = Validator.Validate(Workspace.Load(SourceTree.BackendRoot));

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Generated_files_are_current()
    {
        var stale = Generator.Stale(Workspace.Load(SourceTree.BackendRoot));

        Assert.True(stale.Count == 0,
            $"Generated from the error catalogs but out of date (run `{Generator.Regenerate}` and commit): {string.Join(", ", stale)}");
    }

    /// <summary>
    /// The kind → HTTP status table the hosts answer with (BB.Observability <c>ErrorProblems</c>, used by BB.Web's
    /// <c>ToProblem()</c>) is the table the tool checks catalogs against and writes into ERROR-CATALOG.md (plan §14, E2).
    /// </summary>
    [Fact]
    public void The_runtime_status_table_is_the_tool_table()
    {
        Assert.Equal(
            Rules.HttpStatus.OrderBy(row => row.Key),
            ErrorProblems.HttpStatus.OrderBy(row => row.Key));
    }

    [Fact]
    public void Every_catalog_is_registered()
    {
        var registered = Workspace.Load(SourceTree.BackendRoot).Registry.Owners
            .Where(o => o.Catalog is not null)
            .Select(o => o.Catalog!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var onDisk = CatalogFiles(SourceTree.BackendRoot)
            .Select(path => Path.GetRelativePath(SourceTree.BackendRoot, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(onDisk, registered);
    }

    [Fact]
    public void Owner_registry_matches_the_constitution()
    {
        var article = File.ReadAllText(ConstitutionPath).Replace("\r\n", "\n", StringComparison.Ordinal);
        var rows = OwnerRow().Matches(article).ToDictionary(m => m.Groups["code"].Value, m => m.Groups["catalog"].Value);
        var owners = Workspace.Load(SourceTree.BackendRoot).Registry.Owners;

        Assert.Equal(rows.Keys.Order(StringComparer.Ordinal), owners.Select(o => o.Code).Order(StringComparer.Ordinal));
        foreach (var owner in owners.Where(o => o.Catalog is not null))
        {
            Assert.True(rows[owner.Code] == owner.Catalog,
                $"Constitution 5.3 names backend/{rows[owner.Code]} as the catalog of {owner.Code}; backend/{Workspace.RegistryFileName} names backend/{owner.Catalog}.");
        }
    }

    private static IEnumerable<string> CatalogFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, Workspace.CatalogFileName))
        {
            yield return file;
        }

        foreach (var child in Directory.EnumerateDirectories(folder))
        {
            if (SkippedFolders.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var file in CatalogFiles(child))
            {
                yield return file;
            }
        }
    }
}
