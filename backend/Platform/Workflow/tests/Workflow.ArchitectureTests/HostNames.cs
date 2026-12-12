using System.Text.RegularExpressions;

namespace Workflow.ArchitectureTests;

/// <summary>
/// Finds the names of the business services in the files of the engine (docs/plans/WORKFLOW-PLAN.md §9, invariant 10). The
/// engine learns what a host is only as data — definitions, variables, commands — so its files name none of them: not
/// as a type or a member, not in a topic or a permission code, not in a comment. No name is written here: the names
/// are the folders under backend/Services when the test runs, so a new business service is covered the day it is added.
/// </summary>
internal sealed partial class HostNames(IEnumerable<string> names)
{
    /// <summary>The trees of a service that are read: its code and its tests.</summary>
    private static readonly string[] Trees = ["src", "tests"];

    /// <summary>The project of this scan. Its layer test lists the other services, so it is not read.</summary>
    private static readonly string ThisProject = typeof(HostNames).Assembly.GetName().Name!;

    private readonly HashSet<string> _names = new(names, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Names => _names;

    /// <summary>The business services of the platform: one folder each under backend/Services.</summary>
    public static HostNames OfThePlatform() =>
        new(new DirectoryInfo(WorkflowProjects.BusinessServicesRoot).GetDirectories().Select(folder => folder.Name));

    /// <summary>
    /// The words of <paramref name="text"/> that are a name, in any letter case, or hold one as a part of an
    /// identifier: a name with another word after or before it (BuyingRequest, OpenBuying), or joined to one by an
    /// underscore or a digit (buying_id, BUYING_2). A longer word that only has the letters of a name in it
    /// (outbuying, Buyings) is another word and is not found.
    /// </summary>
    public IReadOnlyList<string> In(string text) => [.. Word().Matches(text).Select(word => word.Value).Where(HoldsAName)];

    /// <summary>
    /// Every name in the text files of the service in <paramref name="serviceRoot"/>, as <c>file(line): word</c>,
    /// the file from that folder on.
    /// </summary>
    public IReadOnlyList<string> InFilesOf(string serviceRoot)
    {
        var found = new List<string>();
        foreach (var file in ScannedFiles(serviceRoot))
        {
            var text = File.ReadAllText(Path.Combine(serviceRoot, file));
            if (text.Contains('\0'))
            {
                // Not a text file.
                continue;
            }

            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                found.AddRange(In(lines[i]).Select(word => $"{file}({i + 1}): {word}"));
            }
        }

        return found;
    }

    /// <summary>The files <see cref="InFilesOf"/> reads, from <paramref name="serviceRoot"/> on, with "/" between folders.</summary>
    public static IReadOnlyList<string> ScannedFiles(string serviceRoot) =>
        [.. Trees
            .Select(tree => Path.Combine(serviceRoot, tree))
            .Where(Directory.Exists)
            .SelectMany(tree => Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(serviceRoot, file).Replace('\\', '/'))
            .Where(IsScanned)
            .Order(StringComparer.Ordinal)];

    /// <summary>
    /// True for a file under <c>src</c> or <c>tests</c>, but for build output (a folder named <c>bin</c> or
    /// <c>obj</c>), a file inside a folder named <c>Examples</c>, and the project of this scan.
    /// <paramref name="relativePath"/> starts at the folder of the service.
    /// </summary>
    public static bool IsScanned(string relativePath)
    {
        var folders = relativePath.Split('/', '\\')[..^1];
        return folders.Length > 0
            && Trees.Contains(folders[0], StringComparer.Ordinal)
            && !(folders.Length > 1 && folders[0] == "tests" && folders[1] == ThisProject)
            && !folders.Any(folder =>
                folder.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || folder.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || folder == "Examples");
    }

    private bool HoldsAName(string word)
    {
        // A name is one part of the word, or several in a row when the name itself has more than one: for a service
        // called PeopleDesk that is PeopleDeskClient, people_desk and PEOPLE_DESK_ID.
        var parts = Part().Matches(word).Select(part => part.Value).ToList();
        for (var first = 0; first < parts.Count; first++)
        {
            for (var count = 1; first + count <= parts.Count; count++)
            {
                if (_names.Contains(string.Concat(parts.Skip(first).Take(count))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A word or an identifier: letters, digits and underscores.</summary>
    [GeneratedRegex("[A-Za-z0-9_]+")]
    private static partial Regex Word();

    /// <summary>
    /// One part of an identifier. It ends before an upper-case start, at a digit and at an underscore: BuyingRequestId
    /// is Buying, Request, Id; BUYING_LINES2 is BUYING, LINES, 2; IBuyingReader is I, Buying, Reader.
    /// </summary>
    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+")]
    private static partial Regex Part();
}
