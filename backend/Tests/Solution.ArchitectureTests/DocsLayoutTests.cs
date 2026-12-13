using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// Code rule 12.4: every document in <c>docs/</c> lives in the folder of its kind, listed in <c>docs/README.md</c>.
/// Beside that index only the project's values sit directly in <c>docs/</c>, no file or folder name has a space, and a plan is
/// <c>docs/plans/&lt;NAME&gt;-PLAN.md</c>.
/// </summary>
public sealed partial class DocsLayoutTests
{
    /// <summary>The folders of <c>docs/</c>. A new one is a decision: add it here, in docs/README.md and in Code rule 12.4.</summary>
    private static readonly string[] Categories = ["architecture", "plans", "reference", "reviews", "status"];

    /// <summary>The files directly in <c>docs/</c>: the index, and the project's values at the path the rules name.</summary>
    private static readonly string[] RootFiles = ["PROJECT-VALUES.md", "README.md"];

    private static string DocsRoot => Path.GetFullPath(Path.Combine(SourceTree.BackendRoot, "..", "docs"));

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9-]*-PLAN\.md$")]
    private static partial Regex PlanName();

    [Fact]
    public void Only_the_index_and_the_project_values_sit_directly_in_docs()
    {
        var files = Directory.GetFiles(DocsRoot).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(RootFiles, files);
    }

    [Fact]
    public void Every_folder_of_docs_is_a_known_category()
    {
        var folders = Directory.GetDirectories(DocsRoot).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(Categories, folders);
    }

    [Fact]
    public void The_index_lists_every_category()
    {
        var index = File.ReadAllText(Path.Combine(DocsRoot, "README.md"));

        var missing = Categories.Where(category => !index.Contains($"`docs/{category}/", StringComparison.Ordinal)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void No_document_or_folder_name_has_a_space()
    {
        var offenders = Directory.EnumerateFileSystemEntries(DocsRoot, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(path).Contains(' ', StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(DocsRoot, path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Plans_are_named_NAME_PLAN_md()
    {
        var offenders = Directory.GetFiles(Path.Combine(DocsRoot, "plans"))
            .Select(path => Path.GetFileName(path))
            .Where(name => !PlanName().IsMatch(name))
            .ToList();

        Assert.Empty(offenders);
    }
}
