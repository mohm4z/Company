using System.Reflection;
using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §3 and §4: business code reaches Redis only through BB.Caching. Only BB.Caching,
/// Notification, Web.Bff and Identity may reference BB.Redis or StackExchange.Redis; Domain and Application layers see
/// only the <c>ICacheInvalidator</c> port (BB.Application), never BB.Caching or FusionCache. Projects are found on disk,
/// so a new service is checked without changing this file.
/// </summary>
public partial class CachingRulesTests
{
    private static readonly string BackendRoot = FindBackendRoot();

    [Fact]
    public void Business_projects_are_found()
    {
        var names = BusinessProjects().Select(Path.GetFileNameWithoutExtension).ToList();

        Assert.Contains("Inventory.Infrastructure", names);
        Assert.Contains("Sales.Api", names);
        Assert.Contains("Audit.Infrastructure", names);
        Assert.DoesNotContain("Identity.Api", names);
    }

    [Fact]
    public void Only_the_allowed_projects_reference_BB_Redis_or_StackExchange_Redis()
    {
        var offenders = AllProjects()
            .Where(project => !MayUseRedis(Path.GetFileNameWithoutExtension(project)))
            .Where(project => RedisReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Business_assemblies_do_not_compile_against_BB_Redis_or_StackExchange_Redis()
    {
        var assemblies = LoadAll(BusinessProjects());
        Assert.Contains(assemblies, assembly => assembly.GetName().Name == "Inventory.Infrastructure");

        var offenders = assemblies
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name is "BB.Redis" or "StackExchange.Redis")
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Domain_and_application_layers_see_only_the_invalidation_port()
    {
        var layers = AllProjects()
            .Where(project => Path.GetFileNameWithoutExtension(project) is { } name
                && (name.EndsWith(".Domain", StringComparison.Ordinal) || name.EndsWith(".Application", StringComparison.Ordinal)))
            .ToList();
        Assert.Contains(layers, project => project.EndsWith("Inventory.Application.csproj", StringComparison.Ordinal));

        var projectOffenders = layers
            .Where(project => CachingImplementationReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative);
        var assemblyOffenders = LoadAll(layers)
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name == "BB.Caching" || reference.Name!.StartsWith("ZiggyCreatures.", StringComparison.Ordinal))
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"));

        Assert.Empty(projectOffenders.Concat(assemblyOffenders));
    }

    /// <summary>
    /// BB.Redis itself, BB.Caching, and the platform pieces the plan names; tests may use anything. Notification's client
    /// package (<c>Platform.Notification.Client</c>) is not one of them: business services reference it.
    /// </summary>
    private static bool MayUseRedis(string name) =>
        name is "BB.Redis" or "BB.Caching" or "Web.Bff"
        || name.StartsWith("Identity.", StringComparison.Ordinal)
        || name.StartsWith("Notification.", StringComparison.Ordinal)
        || name.EndsWith("Tests", StringComparison.Ordinal);

    /// <summary>Product projects of the business services and of the platform services that are not allowed Redis.</summary>
    private static IEnumerable<string> BusinessProjects() =>
        AllProjects().Where(project =>
        {
            var relative = Relative(project);
            var name = Path.GetFileNameWithoutExtension(project);
            return (relative.StartsWith("Services" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    || relative.StartsWith("Platform" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                && !MayUseRedis(name);
        });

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

    private static string FindBackendRoot()
    {
        // A build with --artifacts-path puts the test binaries outside the source tree; this variable then names it.
        if (Environment.GetEnvironmentVariable("COMPANY_BACKEND_ROOT") is { Length: > 0 } root)
        {
            return root;
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Company.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Company.sln not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"<PackageReference\s+Include=""StackExchange\.Redis""|<ProjectReference\s+Include=""[^""]*\BB\.Redis\BB\.Redis\.csproj""", RegexOptions.IgnoreCase)]
    private static partial Regex RedisReference();

    [GeneratedRegex(@"<PackageReference\s+Include=""(ZiggyCreatures\.|Microsoft\.Extensions\.Caching\.)|<ProjectReference\s+Include=""[^""]*\BB\.Caching\BB\.Caching\.csproj""", RegexOptions.IgnoreCase)]
    private static partial Regex CachingImplementationReference();
}
