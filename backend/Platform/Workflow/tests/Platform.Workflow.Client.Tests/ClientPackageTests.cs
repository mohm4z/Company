using System.Text.Json;
using Workflow.Contracts;

namespace Platform.Workflow.Client.Tests;

/// <summary>
/// What a host gets by referencing the client package alone (docs/plans/WORKFLOW-PLAN.md §7): the contracts of the service,
/// and nothing of the engine. This project also references the test support library, which stands on the domain of
/// the engine, so the output folder says nothing here: what the package brings is read from the dependency file of
/// this assembly. The tests of the client's own types join it when those types are written.
/// </summary>
public class ClientPackageTests
{
    [Fact]
    public void The_package_carries_the_topic_a_host_sends_its_commands_to() =>
        Assert.Equal("workflow.commands.v1", WorkflowTopics.Commands);

    [Fact]
    public void The_package_carries_the_topics_a_host_reads() =>
        Assert.Equal(
            new[] { "workflow.cases.v1", "workflow.tasks.v1", "workflow.jobs.v1", "workflow.definitions.v1" },
            new[] { WorkflowTopics.Cases, WorkflowTopics.Tasks, WorkflowTopics.Jobs, WorkflowTopics.Definitions });

    [Fact]
    public void The_package_brings_no_engine_code_and_no_database_library()
    {
        var brought = BroughtBy("Platform.Workflow.Client");

        Assert.Contains("Platform.Workflow.Client", brought);
        Assert.Contains("Workflow.Contracts", brought);
        Assert.DoesNotContain(brought, name =>
            name is "Workflow.Domain" or "Workflow.Application" or "Workflow.Infrastructure" or "Workflow.Api"
            || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || name.StartsWith("Oracle", StringComparison.Ordinal));
    }

    [Fact]
    public void What_a_project_brings_is_read_with_everything_it_depends_on()
    {
        // The reading itself, on a library that is known to stand on the domain of the engine.
        var brought = BroughtBy("Workflow.TestSupport");

        Assert.Contains("Workflow.TestSupport", brought);
        Assert.Contains("Workflow.Domain", brought);
        Assert.Contains("BB.Domain", brought);
        Assert.DoesNotContain("Platform.Workflow.Client", brought);
    }

    /// <summary>
    /// The project, and every project and package it depends on, directly or through another one: read from the
    /// dependency file the build writes next to this assembly.
    /// </summary>
    private static List<string> BroughtBy(string project)
    {
        var file = Path.Combine(AppContext.BaseDirectory, $"{typeof(ClientPackageTests).Assembly.GetName().Name}.deps.json");
        using var dependencies = JsonDocument.Parse(File.ReadAllText(file));
        var target = dependencies.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;

        // Each entry is "name/version" with the names it depends on.
        var needs = dependencies.RootElement.GetProperty("targets").GetProperty(target).EnumerateObject().ToDictionary(
            library => library.Name[..library.Name.IndexOf('/', StringComparison.Ordinal)],
            library => library.Value.TryGetProperty("dependencies", out var named)
                ? named.EnumerateObject().Select(need => need.Name).ToList()
                : [],
            StringComparer.Ordinal);
        Assert.Contains(project, needs.Keys);

        var brought = new HashSet<string>(StringComparer.Ordinal);
        var next = new Stack<string>([project]);
        while (next.TryPop(out var name))
        {
            if (brought.Add(name) && needs.TryGetValue(name, out var named))
            {
                named.ForEach(next.Push);
            }
        }

        return [.. brought.Order(StringComparer.Ordinal)];
    }
}
