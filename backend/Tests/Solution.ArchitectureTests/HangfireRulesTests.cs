using System.Reflection;
using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md §5: Hangfire stays behind BB.Jobs. Only BB.Jobs, the storage fork
/// (BB.Jobs.OracleStorage), the per-service workers (<c>*.Worker</c>) and the jobs' own test projects may reference
/// Hangfire packages or the storage fork. The API, application and domain layers of every service reference neither
/// Hangfire nor BB.Jobs: an API reaches jobs through the BFF and the worker's endpoints, business code through its own
/// ports. Projects are found on disk, so a new service is checked without changing this file.
/// </summary>
public partial class HangfireRulesTests
{
    private static readonly string BackendRoot = SourceTree.BackendRoot;

    [Fact]
    public void The_jobs_projects_are_found()
    {
        var names = AllProjects().Select(Path.GetFileNameWithoutExtension).ToList();

        Assert.Contains("BB.Jobs", names);
        Assert.Contains("BB.Jobs.OracleStorage", names);
        Assert.Contains("Sales.Api", names);
    }

    [Fact]
    public void Only_the_allowed_projects_reference_Hangfire_or_the_storage_fork()
    {
        var offenders = AllProjects()
            .Where(project => !MayUseHangfire(Path.GetFileNameWithoutExtension(project)))
            .Where(project => HangfireReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Api_application_and_domain_layers_do_not_reference_Hangfire_or_BB_Jobs()
    {
        var layers = AllProjects()
            .Where(project => Path.GetFileNameWithoutExtension(project) is { } name
                && (name.EndsWith(".Api", StringComparison.Ordinal)
                    || name.EndsWith(".Application", StringComparison.Ordinal)
                    || name.EndsWith(".Domain", StringComparison.Ordinal)))
            .ToList();
        Assert.Contains(layers, project => project.EndsWith("Sales.Api.csproj", StringComparison.Ordinal));

        var projectOffenders = layers
            .Where(project => JobsReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative);
        var assemblies = LoadAll(layers);
        Assert.Contains(assemblies, assembly => assembly.GetName().Name == "Sales.Api");
        var assemblyOffenders = assemblies
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => IsJobsAssembly(reference.Name!))
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"));

        Assert.Empty(projectOffenders.Concat(assemblyOffenders));
    }

    [Fact]
    public void Product_assemblies_outside_the_jobs_projects_do_not_compile_against_Hangfire()
    {
        var products = AllProjects()
            .Where(project => !Relative(project).StartsWith("Tests" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(project => !MayUseHangfire(Path.GetFileNameWithoutExtension(project)));
        var assemblies = LoadAll(products);
        Assert.Contains(assemblies, assembly => assembly.GetName().Name == "Sales.Infrastructure");

        var offenders = assemblies
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name!.StartsWith("Hangfire", StringComparison.Ordinal) || reference.Name == "BB.Jobs.OracleStorage")
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"))
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>The projects §5 allows to reference Hangfire.</summary>
    private static bool MayUseHangfire(string name) =>
        name is "BB.Jobs" or "BB.Jobs.OracleStorage" or "BB.Jobs.Tests" or "BB.Jobs.OracleStorage.Tests" or "BB.Jobs.OracleStorage.Tests.Host"
        || name.EndsWith(".Worker", StringComparison.Ordinal);

    private static bool IsJobsAssembly(string name) =>
        name.StartsWith("Hangfire", StringComparison.Ordinal) || name is "BB.Jobs" or "BB.Jobs.OracleStorage";

    private static List<Assembly> LoadAll(IEnumerable<string> projects) =>
        [.. projects.Select(project => TryLoad(Path.GetFileNameWithoutExtension(project))).OfType<Assembly>()];

    private static IEnumerable<string> AllProjects() =>
        Directory.EnumerateFiles(BackendRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal);

    private static Assembly? TryLoad(string name)
    {
        try
        {
            return Assembly.Load(name);
        }
        catch (FileNotFoundException)
        {
            // Not referenced by this test project: the csproj check covers it.
            return null;
        }
    }

    private static string Relative(string path) => Path.GetRelativePath(BackendRoot, path);

    [GeneratedRegex(@"<PackageReference\s+Include=""Hangfire\.|<ProjectReference\s+Include=""[^""]*\bBB\.Jobs\.OracleStorage\.csproj""", RegexOptions.IgnoreCase)]
    private static partial Regex HangfireReference();

    [GeneratedRegex(@"<PackageReference\s+Include=""Hangfire\.|<ProjectReference\s+Include=""[^""]*\bBB\.Jobs(\.OracleStorage)?\.csproj""", RegexOptions.IgnoreCase)]
    private static partial Regex JobsReference();
}
