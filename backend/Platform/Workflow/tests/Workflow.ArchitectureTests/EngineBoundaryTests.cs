namespace Workflow.ArchitectureTests;

/// <summary>
/// The boundary of docs/plans/WORKFLOW-PLAN.md §0 and §12.1: the engine calls no service, keeps no state outside Oracle and
/// names no host. The first two tests carry the names the plan gives them in §9 (invariants 6 and 10).
/// </summary>
public class EngineBoundaryTests
{
    /// <summary>Libraries that call out over HTTP. The engine reaches other systems through Kafka only.</summary>
    private static readonly string[] OutboundHttpLibraries =
    [
        "System.Net.Http", "System.Net.Requests", "System.Net.WebClient", "Microsoft.Extensions.Http",
        "Refit", "RestSharp", "Flurl.Http", "Grpc.Net.Client",
    ];

    /// <summary>Redis and SignalR in every form a project could reference them.</summary>
    private static readonly string[] RedisAndSignalR =
    [
        "StackExchange.Redis", "BB.Redis", "BB.Caching", "ZiggyCreatures", "Microsoft.Extensions.Caching.StackExchangeRedis",
        "Microsoft.AspNetCore.SignalR",
    ];

    [Fact]
    public void engine_assemblies_make_no_http_calls()
    {
        var offenders = WorkflowProjects.All
            .SelectMany(project => WorkflowProjects.References(project)
                .Where(reference => IsOneOf(reference, OutboundHttpLibraries))
                .Select(reference => $"{project} -> {reference}"))
            .ToList();

        Assert.True(offenders.Count == 0,
            "The engine makes no outbound HTTP call: work another system must do is a job, taken from Kafka. Found: "
            + string.Join(", ", offenders));
    }

    [Fact]
    public void engine_source_names_no_host()
    {
        // The business services of the platform, read from the folders under backend/Services now: nothing lists them here.
        var hosts = HostNames.OfThePlatform();
        Assert.NotEmpty(hosts.Names);

        // Both trees of the service are read, its code and its tests.
        var files = HostNames.ScannedFiles(WorkflowProjects.ServiceRoot);
        Assert.Contains(files, file => file.StartsWith("src/", StringComparison.Ordinal));
        Assert.Contains(files, file => file.StartsWith("tests/", StringComparison.Ordinal));

        var found = hosts.InFilesOf(WorkflowProjects.ServiceRoot);

        Assert.True(found.Count == 0,
            $"A file of the engine names a business service ({string.Join(", ", hosts.Names.Order(StringComparer.Ordinal))}). "
            + "What a host is reaches the engine only as data, so write the code, its tests and their comments without "
            + "the name, or move a worked example into a folder named Examples. Found, as file(line): word\n"
            + string.Join("\n", found));
    }

    [Fact]
    public void No_project_references_redis_or_signalr()
    {
        var compiled = WorkflowProjects.All
            .SelectMany(project => WorkflowProjects.References(project)
                .Where(reference => IsOneOf(reference, RedisAndSignalR))
                .Select(reference => $"{project} -> {reference}"));
        var declared = WorkflowProjects.All
            .SelectMany(project => WorkflowProjects.PackageReferences(project).Concat(WorkflowProjects.ProjectReferences(project))
                .Where(reference => IsOneOf(reference, RedisAndSignalR))
                .Select(reference => $"{project}.csproj -> {reference}"));

        Assert.Empty(compiled.Concat(declared));
    }

    /// <summary>True for a library of <paramref name="libraries"/> and for the packages under its name (X and X.Y).</summary>
    private static bool IsOneOf(string reference, string[] libraries) =>
        libraries.Any(library => reference == library || reference.StartsWith(library + ".", StringComparison.Ordinal));
}
