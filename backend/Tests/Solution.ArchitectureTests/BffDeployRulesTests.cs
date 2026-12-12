using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Solution.ArchitectureTests;

/// <summary>
/// PR 9 review finding 1: in Kubernetes Web.Bff reaches each API and job server through its Service, whose port is the
/// chart's Service port (80), not the container port (8080) that appsettings.json uses for Compose. The BFF's Helm
/// values override every YARP destination with the Service DNS name on that port.
/// </summary>
public class BffDeployRulesTests
{
    private static readonly string BackendRoot = SourceTree.BackendRoot;
    private static readonly string ChartRoot = Path.Combine(BackendRoot, "deploy", "helm", "platform-service");

    [Fact]
    public void Every_bff_destination_uses_a_chart_service_on_the_service_port_in_kubernetes()
    {
        var servicePort = ServicePort();
        var serviceNames = ChartServiceNames();
        var overrides = HelmConfiguration();
        var destinations = DefaultDestinations();
        Assert.NotEmpty(destinations);
        Assert.Contains("ReverseProxy:Clusters:sales-worker:Destinations:primary:Address", destinations.Keys);
        Assert.Contains("ReverseProxy:Clusters:inventory-worker:Destinations:primary:Address", destinations.Keys);

        var problems = new List<string>();
        foreach (var key in destinations.Keys)
        {
            var address = overrides[key];
            if (address is null)
            {
                problems.Add($"{key}: no override in BFF/deploy/helm/values.yaml");
                continue;
            }

            var uri = new Uri(address);
            if (!serviceNames.Contains(uri.Host))
            {
                problems.Add($"{key}: {uri.Host} is not the service name of any chart values file");
            }

            if (uri.Port != servicePort)
            {
                problems.Add($"{key}: port {uri.Port}, the chart's Service listens on {servicePort}");
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void The_compose_defaults_keep_the_container_port()
    {
        // Compose has no Service in front of a container: Web.Bff calls <service>:8080 directly.
        var containerPort = Number(File.ReadAllText(Path.Combine(ChartRoot, "values.yaml")), "containerPort");
        var wrong = DefaultDestinations()
            .Where(d => new Uri(d.Value).Port != containerPort)
            .Select(d => $"{d.Key} = {d.Value}")
            .ToList();

        Assert.Empty(wrong);
    }

    /// <summary>The chart's Service port, from templates/service.yaml.</summary>
    private static int ServicePort()
    {
        var text = File.ReadAllText(Path.Combine(ChartRoot, "templates", "service.yaml"));
        var match = Regex.Match(text, @"(?m)^\s+port:\s*(\d+)\s*$");
        Assert.True(match.Success, "templates/service.yaml has no port");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The Kubernetes Service names: the `service:` of every values file on the shared chart.</summary>
    private static HashSet<string> ChartServiceNames()
    {
        var names = Directory.EnumerateFiles(BackendRoot, "values*.yaml", SearchOption.AllDirectories)
            .Where(path => path.Contains(Path.Combine("deploy", "helm") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !path.Contains("platform-service", StringComparison.Ordinal))
            .Select(path => Regex.Match(File.ReadAllText(path), @"(?m)^service:\s*(\S+)\s*$"))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("sales-worker", names);
        Assert.Contains("inventory-worker", names);
        return names;
    }

    /// <summary>The YARP destination addresses of appsettings.json (the Compose defaults).</summary>
    private static Dictionary<string, string> DefaultDestinations()
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(BackendRoot, "BFF", "Web.Bff", "appsettings.json"), optional: false, reloadOnChange: false)
            .Build();

        return configuration.GetSection("ReverseProxy:Clusters").GetChildren()
            .SelectMany(cluster => cluster.GetSection("Destinations").GetChildren())
            .Select(destination => destination.GetSection("Address"))
            .Where(address => address.Value is not null)
            .ToDictionary(address => address.Path, address => address.Value!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The `env:` block of the BFF's Helm values, read through the environment-variable
    /// provider as the pod reads it (so a misspelt `__` path shows up as a missing override).
    /// </summary>
    private static IConfiguration HelmConfiguration()
    {
        var values = File.ReadAllText(Path.Combine(BackendRoot, "BFF", "deploy", "helm", "values.yaml")).Replace("\r\n", "\n", StringComparison.Ordinal);
        var env = Regex.Match(values, @"(?ms)^env:\n((?:[ ]+.*\n|[ ]*\n)*)");
        Assert.True(env.Success, "BFF values.yaml has no env block");

        var prefix = "BFFDEPLOYTEST_" + Guid.NewGuid().ToString("N")[..8] + "_";
        var names = new List<string>();
        try
        {
            foreach (Match line in Regex.Matches(env.Groups[1].Value, @"(?m)^[ ]{2}([A-Za-z0-9_.\-]+):\s*""?([^""\n]*?)""?\s*$"))
            {
                names.Add(prefix + line.Groups[1].Value);
                Environment.SetEnvironmentVariable(prefix + line.Groups[1].Value, line.Groups[2].Value);
            }

            var helm = new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build();
            // Snapshot: the variables are removed again below.
            return new ConfigurationBuilder().AddInMemoryCollection(helm.AsEnumerable()).Build();
        }
        finally
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    private static int Number(string yaml, string key)
    {
        var match = Regex.Match(yaml, @"(?m)^" + Regex.Escape(key) + @":\s*(\d+)\s*$");
        Assert.True(match.Success, key + " not found");
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
