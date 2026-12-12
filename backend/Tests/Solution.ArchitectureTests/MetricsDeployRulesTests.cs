using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// Round-3 A-08: the alert rules and the dashboard stay in step with each other and with the code: every platform
/// (<c>company_*</c>) and Integration (<c>integration_*</c>, docs/plans/INTEGRATION-PLAN.md §15) series they use is an instrument.
/// </summary>
public sealed partial class MetricsDeployRulesTests
{
    private static string Alerts => File.ReadAllText(Path.Combine(SourceTree.BackendRoot, "observability", "metrics", "alerts.yaml"));

    private static string PrometheusRule => File.ReadAllText(Path.Combine(SourceTree.BackendRoot, "deploy", "observability", "prometheus-rule.yaml"));

    private static string Dashboard => File.ReadAllText(Path.Combine(SourceTree.BackendRoot, "deploy", "observability", "dashboards", "company-services.json"));

    [GeneratedRegex(@"(?<!labels\.)\b(?:company|integration)_[a-z_]+")]
    private static partial Regex PrometheusName();

    [GeneratedRegex(@"""((?:company|integration)\.[a-z_.]+)""")]
    private static partial Regex InstrumentName();

    [Fact]
    public void The_PrometheusRule_carries_the_same_groups_as_alerts_yaml()
    {
        Assert.Equal(Groups(Alerts), Groups(PrometheusRule));
    }

    [Fact]
    public void Every_platform_metric_in_the_dashboard_and_alerts_exists_in_the_code()
    {
        var instruments = Directory.EnumerateFiles(SourceTree.BackendRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => InstrumentName().Matches(File.ReadAllText(path)).Select(m => m.Groups[1].Value.Replace('.', '_')))
            .ToHashSet();
        Assert.NotEmpty(instruments);

        var used = PrometheusName().Matches(Alerts + Dashboard).Select(m => m.Value).Distinct().ToList();
        Assert.NotEmpty(used);

        // The exporter adds the unit (_seconds) to some names, _total to counters and _bucket/_sum/_count to histograms.
        string[] suffixes = ["", "_total", "_seconds", "_seconds_bucket", "_seconds_sum", "_seconds_count"];
        var unknown = used.Where(name => !instruments.Any(instrument => suffixes.Any(suffix => name == instrument + suffix))).ToList();
        Assert.True(unknown.Count == 0, "Metrics used but not defined in code: " + string.Join(", ", unknown));
    }

    /// <summary>The <c>groups:</c> list, with its indentation removed, so both files compare line by line.</summary>
    private static List<string> Groups(string yaml)
    {
        var lines = yaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, line => line.TrimStart().StartsWith("groups:", StringComparison.Ordinal));
        Assert.True(start >= 0, "No groups: in the file.");
        return lines.Skip(start + 1).Where(line => line.Trim().Length > 0).Select(line => line.Trim()).ToList();
    }
}
