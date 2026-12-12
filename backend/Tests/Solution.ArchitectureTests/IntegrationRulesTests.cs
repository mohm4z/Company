using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md §4: a connector is vendor code that only maps and calls, so it sees the SDK and the
/// contracts and nothing else; only the three Integration hosts load connectors; and business services reach the
/// Integration service only through <c>Platform.Integration.Client</c> and <c>Integration.Contracts</c>. Projects are
/// read from disk, so a new connector or service is checked without changing this file.
/// </summary>
public partial class IntegrationRulesTests
{
    private static readonly string BackendRoot = SourceTree.BackendRoot;

    private static readonly HashSet<string> ConnectorAllowed = ["Integration.Connectors.Abstractions", "Integration.Contracts"];

    private static readonly HashSet<string> Hosts = ["Integration.Api", "Integration.Worker", "Integration.Gateway"];

    private static readonly HashSet<string> ServiceAllowed = ["Platform.Integration.Client", "Integration.Contracts"];

    [Fact]
    public void Connectors_are_found()
    {
        var names = Connectors().Select(Path.GetFileNameWithoutExtension).ToList();

        Assert.Contains("Integration.Connectors.MockPartner", names);
    }

    [Fact]
    public void Connectors_reference_only_the_SDK_and_the_contracts()
    {
        var offenders = Connectors()
            .SelectMany(p => References(p).Where(r => !ConnectorAllowed.Contains(r)).Select(r => $"{Relative(p)} -> {r}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Connectors_use_no_storage_messaging_or_host_packages()
    {
        var offenders = Connectors()
            .Where(p => ForbiddenConnectorPackage().IsMatch(File.ReadAllText(p)) || File.ReadAllText(p).Contains("Sdk=\"Microsoft.NET.Sdk.Web\"", StringComparison.Ordinal))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Only_the_Integration_hosts_reference_connectors()
    {
        var connectorNames = Connectors().Select(Path.GetFileNameWithoutExtension).ToHashSet();
        var offenders = ProductProjects()
            .Where(p => !Hosts.Contains(Path.GetFileNameWithoutExtension(p)))
            .SelectMany(p => References(p).Where(connectorNames.Contains).Select(r => $"{Relative(p)} -> {r}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_connector_SDK_depends_only_on_the_contracts()
    {
        var sdk = ProductProjects().Single(p => Path.GetFileNameWithoutExtension(p) == "Integration.Connectors.Abstractions");

        Assert.All(References(sdk), r => Assert.Equal("Integration.Contracts", r));
    }

    [Fact]
    public void Business_services_and_other_platform_services_reach_Integration_only_through_the_client_and_contracts()
    {
        var integrationProjects = ProductProjects()
            .Where(p => p.Contains(Path.Combine("Platform", "Integration") + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet();
        Assert.Contains("Platform.Integration.Client", integrationProjects);

        var offenders = ProductProjects()
            .Where(p => !p.Contains(Path.Combine("Platform", "Integration") + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(p => References(p)
                .Where(r => integrationProjects.Contains(r) && !ServiceAllowed.Contains(r))
                .Select(r => $"{Relative(p)} -> {r}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_mock_partner_tool_is_not_referenced_by_product_code()
    {
        var offenders = ProductProjects()
            .Where(p => References(p).Contains("MockPartner"))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    private static IEnumerable<string> Connectors() =>
        ProductProjects().Where(p => Path.GetFileNameWithoutExtension(p).StartsWith("Integration.Connectors.", StringComparison.Ordinal)
            && Path.GetFileNameWithoutExtension(p) != "Integration.Connectors.Abstractions");

    private static IEnumerable<string> ProductProjects() =>
        Directory.EnumerateFiles(BackendRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "tests" or "Tests"));

    private static List<string> References(string project) =>
        ProjectReference().Matches(File.ReadAllText(project))
            .Select(m => Path.GetFileNameWithoutExtension(m.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar)))
            .ToList();

    private static string Relative(string path) => Path.GetRelativePath(BackendRoot, path);

    [GeneratedRegex(@"<ProjectReference\s+Include=""(?<path>[^""]+)""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"<PackageReference\s+Include=""(Microsoft\.EntityFrameworkCore[^""]*|Oracle\.[^""]*|Confluent\.Kafka|StackExchange\.Redis|Microsoft\.AspNetCore\.[^""]*|Grpc\.[^""]*|Hangfire[^""]*)""")]
    private static partial Regex ForbiddenConnectorPackage();
}
