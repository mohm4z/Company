using System.Text.Json;
using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md §4 and §5.3 (D23, D24), phase I1: no gRPC client can skip the per-call load balancing, and
/// internal gRPC services stay on their own port, behind service tokens, out of Web.Bff's reach. Source and settings
/// are read from disk, so a new service or caller is checked without changing this file. Test projects (folders
/// <c>Tests</c> / <c>tests</c>) may build raw channels on purpose.
/// </summary>
public partial class GrpcRulesTests
{
    private const string BuildingBlock = "BB.Grpc";

    private static readonly string BackendRoot = SourceTree.BackendRoot;

    [Fact]
    public void Only_BB_Grpc_creates_channels_or_gRPC_clients()
    {
        var offenders = ProductSources()
            .Where(f => !InBuildingBlock(f.Path) && ChannelCreation().IsMatch(WithoutComments(f.Text)))
            .Select(f => Relative(f.Path))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Only_BB_Grpc_references_the_gRPC_client_and_server_packages()
    {
        var offenders = ProductProjects()
            .Where(p => Path.GetFileNameWithoutExtension(p) != BuildingBlock)
            .Where(p => GrpcPackage().IsMatch(File.ReadAllText(p)))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void gRPC_services_are_mapped_only_through_MapPlatformGrpcService_which_keeps_them_on_the_gRPC_port()
    {
        var direct = ProductSources()
            .Where(f => !InBuildingBlock(f.Path) && DirectMapping().IsMatch(WithoutComments(f.Text)))
            .Select(f => Relative(f.Path))
            .ToList();
        var mapping = File.ReadAllText(Path.Combine(BackendRoot, "BuildingBlocks", BuildingBlock, "Server", "GrpcServerExtensions.cs"));

        Assert.Empty(direct);
        Assert.Matches(@"MapGrpcService<TService>\(\)\.RequireHost\(host\)", mapping);
    }

    [Fact]
    public void Every_mapped_gRPC_service_requires_a_service_caller()
    {
        var mapped = ProductSources()
            .SelectMany(f => PlatformMapping().Matches(WithoutComments(f.Text)).Select(m => (File: Relative(f.Path), Call: m.Value)))
            .ToList();
        Assert.Contains(mapped, m => m.Call.Contains("SalesInternalGrpcService", StringComparison.Ordinal));

        Assert.All(mapped, m => Assert.Contains(".RequireServiceCaller(", m.Call, StringComparison.Ordinal));
    }

    [Fact]
    public void Web_Bff_has_no_route_or_cluster_to_a_gRPC_port()
    {
        var grpcPorts = GrpcPorts();
        Assert.Contains(8081, grpcPorts);
        Assert.Contains(5086, grpcPorts);
        // Integration.Api's local gRPC port (phase I3): partner queries (I6) reach Sales from the Gateway, never the BFF.
        Assert.Contains(5084, grpcPorts);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(BackendRoot, "BFF", "Web.Bff"), "appsettings*.json"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            var addresses = Addresses(json.RootElement).ToList();
            Assert.NotEmpty(addresses);
            Assert.All(addresses, address =>
            {
                var uri = new Uri(address);
                Assert.DoesNotContain(uri.Port, grpcPorts);
                Assert.DoesNotContain("-grpc", uri.Host, StringComparison.Ordinal);
                Assert.NotEqual("dns", uri.Scheme);
            });
        }
    }

    /// <summary>
    /// Phase I7 (§12): no BFF route can carry a gRPC call. A gRPC path's first segment is <c>package.Service</c>, so every
    /// route must start with a literal segment without a dot (no root catch-all), and the integration routes go to the
    /// HTTP port of <c>integration-api</c> (8080, local 5081), never its gRPC port.
    /// </summary>
    [Fact]
    public void Web_Bff_routes_match_no_gRPC_path_and_integration_goes_to_its_HTTP_port()
    {
        var folder = Path.Combine(BackendRoot, "BFF", "Web.Bff");
        using var main = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "appsettings.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var proxy = main.RootElement.GetProperty("ReverseProxy");
        var paths = proxy.GetProperty("Routes").EnumerateObject()
            .Select(route => (route.Name, Path: route.Value.GetProperty("Match").GetProperty("Path").GetString()!))
            .ToList();

        Assert.NotEmpty(paths);
        Assert.All(paths, route =>
        {
            var first = route.Path.TrimStart('/').Split('/')[0];
            Assert.False(first.Length == 0 || first.StartsWith('{') || first.Contains('.', StringComparison.Ordinal),
                $"Route '{route.Name}' ({route.Path}) could match a gRPC path (/package.Service/Method).");
        });
        Assert.Contains(paths, r => r.Name == "integration" && r.Path == "/api/integration/{**catch-all}");
        Assert.Contains(paths, r => r.Name == "integration-openapi");
        Assert.Contains(paths, r => r.Name == "integration-swagger");

        var grpcPorts = GrpcPorts();
        var container = new Uri(proxy.GetProperty("Clusters").GetProperty("integration").GetProperty("Destinations").GetProperty("primary").GetProperty("Address").GetString()!);
        Assert.Equal(("integration-api", 8080), (container.Host, container.Port));
        using var development = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "appsettings.Development.json")), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
        var local = new Uri(development.RootElement.GetProperty("ReverseProxy").GetProperty("Clusters").GetProperty("integration").GetProperty("Destinations").GetProperty("primary").GetProperty("Address").GetString()!);
        Assert.Equal(5081, local.Port);
        Assert.DoesNotContain(container.Port, grpcPorts);
        Assert.DoesNotContain(local.Port, grpcPorts);
    }

    [Fact]
    public void Web_Bff_deployments_set_no_address_of_a_gRPC_port()
    {
        var grpcPorts = GrpcPorts();
        // The web-bff service of the multipod compose file (up to the next service) and the BFF's Helm values.
        var compose = File.ReadAllText(Path.Combine(BackendRoot, "docker-compose.multipod.yml"));
        var start = compose.IndexOf("\n  web-bff:", StringComparison.Ordinal);
        Assert.True(start >= 0, "web-bff not found in docker-compose.multipod.yml");
        var next = BffComposeServiceEnd().Match(compose, start + 1);
        var texts = new List<string> { next.Success ? compose[start..next.Index] : compose[start..] };
        texts.AddRange(Directory.EnumerateFiles(Path.Combine(BackendRoot, "BFF", "deploy"), "*.yaml", SearchOption.AllDirectories).Select(File.ReadAllText));

        var addresses = texts.SelectMany(t => UrlInText().Matches(t).Select(m => m.Value)).ToList();
        Assert.All(addresses, address =>
        {
            var uri = new Uri(address);
            Assert.False(grpcPorts.Contains(uri.Port), $"{address} is a gRPC port");
            Assert.DoesNotContain("-grpc", uri.Host, StringComparison.Ordinal);
            Assert.NotEqual("dns", uri.Scheme);
        });
    }

    [Fact]
    public void The_chart_serves_gRPC_through_a_headless_Service_of_ready_pods_and_sales_enables_it()
    {
        var chart = Path.Combine(BackendRoot, "deploy", "helm", "platform-service");
        var service = File.ReadAllText(Path.Combine(chart, "templates", "service-grpc.yaml"));
        var deployment = File.ReadAllText(Path.Combine(chart, "templates", "deployment.yaml"));
        var policy = File.ReadAllText(Path.Combine(chart, "templates", "networkpolicy-grpc.yaml"));
        var sales = File.ReadAllText(Path.Combine(BackendRoot, "Services", "Sales", "deploy", "helm", "values.yaml"));
        var ingress = File.ReadAllText(Path.Combine(chart, "templates", "ingress.yaml"));

        Assert.Contains("clusterIP: None", service, StringComparison.Ordinal);
        Assert.Contains("publishNotReadyAddresses: false", service, StringComparison.Ordinal);
        Assert.Contains("-grpc", service, StringComparison.Ordinal);
        Assert.Contains("preStop", deployment, StringComparison.Ordinal);
        Assert.Contains("port: grpc", policy, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^grpc:\s*\r?\n\s+enabled:\s*true", sales);
        Assert.DoesNotContain("grpc", ingress, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Compose_callers_use_the_dns_resolver()
    {
        var compose = File.ReadAllText(Path.Combine(BackendRoot, "docker-compose.multipod.yml"));
        var addresses = Regex.Matches(compose, @"Grpc__Clients__\w+__Address:\s*(\S+)").Select(m => m.Groups[1].Value).ToList();

        Assert.NotEmpty(addresses);
        Assert.All(addresses, a => Assert.StartsWith("dns:///", a, StringComparison.Ordinal));
    }

    /// <summary>8081 (containers) and every <c>Grpc:Port</c> of a service's appsettings (local development ports).</summary>
    private static HashSet<int> GrpcPorts()
    {
        var ports = new HashSet<int> { 8081 };
        foreach (var file in Directory.EnumerateFiles(BackendRoot, "appsettings*.json", SearchOption.AllDirectories)
                     .Where(p => !p.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            if (json.RootElement.TryGetProperty("Grpc", out var grpc) && grpc.TryGetProperty("Port", out var port))
            {
                ports.Add(port.GetInt32());
            }
        }

        return ports;
    }

    private static IEnumerable<string> Addresses(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "Address" && property.Value.ValueKind == JsonValueKind.String)
                    {
                        yield return property.Value.GetString()!;
                    }

                    foreach (var nested in Addresses(property.Value))
                    {
                        yield return nested;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var nested in Addresses(item))
                    {
                        yield return nested;
                    }
                }

                break;
        }
    }

    private static bool InBuildingBlock(string path) =>
        path.Contains(Path.DirectorySeparatorChar + BuildingBlock + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static IEnumerable<(string Path, string Text)> ProductSources() =>
        Directory.EnumerateFiles(BackendRoot, "*.cs", SearchOption.AllDirectories)
            .Where(IsProduct)
            .Select(path => (path, File.ReadAllText(path)));

    private static IEnumerable<string> ProductProjects() =>
        Directory.EnumerateFiles(BackendRoot, "*.csproj", SearchOption.AllDirectories).Where(IsProduct);

    private static bool IsProduct(string path) =>
        !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "tests" or "Tests");

    private static string Relative(string path) => Path.GetRelativePath(BackendRoot, path);

    private static string WithoutComments(string source) => Comments().Replace(source, string.Empty);

    [GeneratedRegex(@"GrpcChannel\.ForAddress|new\s+GrpcChannel\b|\bAddGrpcClient\b|\bAddCodeFirstGrpcClient\b")]
    private static partial Regex ChannelCreation();

    [GeneratedRegex(@"<PackageReference\s+Include=""(Grpc\.Net\.Client|Grpc\.Net\.ClientFactory|Grpc\.AspNetCore[^""]*)""")]
    private static partial Regex GrpcPackage();

    [GeneratedRegex(@"\.MapGrpcService\s*<")]
    private static partial Regex DirectMapping();

    [GeneratedRegex(@"\.MapPlatformGrpcService\s*<[^;]*;")]
    private static partial Regex PlatformMapping();

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"\n  [a-z0-9-]+:\s*\n")]
    private static partial Regex BffComposeServiceEnd();

    [GeneratedRegex(@"(https?|dns)://[^\s""',]+")]
    private static partial Regex UrlInText();
}
