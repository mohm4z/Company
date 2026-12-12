using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// Round-3 item 3: every service runs at least two pods, so losing one pod (a restart, a drained node) never takes a
/// service down. The shared chart's defaults give 2; no service's values file may lower them.
/// </summary>
public partial class DeployRulesTests
{
    private static readonly string BackendRoot = SourceTree.BackendRoot;

    [Fact]
    public void The_chart_defaults_to_two_pods_and_a_disruption_budget()
    {
        var values = File.ReadAllText(Path.Combine(BackendRoot, "deploy", "helm", "platform-service", "values.yaml"));

        Assert.True(Number(values, "replicas") >= 2);
        Assert.True(Number(values, "minReplicas") >= 2);
        Assert.Matches(@"(?m)^podDisruptionBudget:\s*\n\s+maxUnavailable:\s*1\b", values.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(BackendRoot, "deploy", "helm", "platform-service", "templates", "pdb.yaml")));
    }

    [Fact]
    public void No_service_lowers_the_pod_count_below_two()
    {
        // values.yaml and the job servers' values.worker.yaml (background jobs J4).
        var files = Directory.EnumerateFiles(BackendRoot, "values*.yaml", SearchOption.AllDirectories)
            .Where(path => path.Contains(Path.Combine("deploy", "helm") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !path.Contains("platform-service", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);

        var offenders = files
            .Select(file => (File: Path.GetRelativePath(BackendRoot, file), Text: File.ReadAllText(file)))
            .Where(f => Number(f.Text, "replicas") is < 2 || Number(f.Text, "minReplicas") is < 2)
            .Select(f => f.File)
            .ToList();

        Assert.Empty(offenders);
    }

    private static int? Number(string yaml, string key)
    {
        var match = Regex.Match(yaml, @"(?m)^\s*" + Regex.Escape(key) + @":\s*(\d+)\s*$");
        return match.Success ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }
}
