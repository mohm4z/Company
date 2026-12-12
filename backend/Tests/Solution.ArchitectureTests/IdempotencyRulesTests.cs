using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>Round-3 B-03: every create endpoint accepts an <c>Idempotency-Key</c> (BB.Web <c>WithIdempotency</c>).</summary>
public sealed partial class IdempotencyRulesTests
{
    /// <summary>A MapPost and its chain up to the statement's end; group 1 is the handler's name.</summary>
    [GeneratedRegex(@"\.MapPost\(\s*""[^""]*""\s*,\s*(\w+)\)(?<chain>[^;]*);", RegexOptions.Singleline)]
    private static partial Regex MapPost();

    /// <summary>
    /// Create endpoints that must not keep their response: BB.Web's idempotency filter stores the first response for 24 h,
    /// and these return a secret that is shown once (docs/plans/INTEGRATION-PLAN.md §9). Each is documented as not idempotent.
    /// </summary>
    private static readonly string[] Exempt = ["PartnerEndpoints.cs: CreateKey"];

    [Fact]
    public void Every_create_endpoint_takes_an_idempotency_key()
    {
        var endpointFiles = Directory.EnumerateFiles(SourceTree.BackendRoot, "*Endpoints.cs", SearchOption.AllDirectories)
            .Where(path => path.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && path.Contains(".Api", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(endpointFiles);

        var creates = endpointFiles
            .SelectMany(path => MapPost().Matches(File.ReadAllText(path)).Select(match => (path, match)))
            .Where(m => m.match.Groups[1].Value.StartsWith("Create", StringComparison.Ordinal)
                || m.match.Groups[1].Value.StartsWith("Assign", StringComparison.Ordinal))
            .ToList();
        Assert.True(creates.Count >= 5, $"Expected the create endpoints of Sales, Inventory, Identity and AuthZ; found {creates.Count}.");

        var missing = creates
            .Where(m => !m.match.Groups["chain"].Value.Contains(".WithIdempotency(", StringComparison.Ordinal))
            .Select(m => $"{Path.GetFileName(m.path)}: {m.match.Groups[1].Value}")
            .Except(Exempt, StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, "Create endpoints without .WithIdempotency(): " + string.Join(", ", missing));
    }
}
