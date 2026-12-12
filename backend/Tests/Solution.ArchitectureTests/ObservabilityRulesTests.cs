using System.Reflection;
using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/LOGGING-PLAN.md §5 "Enforcement": every host uses BB.Observability, Serilog and Elastic stay inside it, and no
/// host sets up problem details or exception handling on its own (so a new service cannot skip the error id).
/// Hosts are found on disk, so a new service is checked without changing this file.
/// </summary>
public partial class ObservabilityRulesTests
{
    private const string BuildingBlock = "BB.Observability";

    private static readonly string BackendRoot = FindBackendRoot();

    public static TheoryData<string> Hosts()
    {
        var data = new TheoryData<string>();
        foreach (var project in HostProjects())
        {
            data.Add(Relative(project));
        }

        return data;
    }

    [Fact]
    public void Hosts_are_found()
    {
        var names = HostProjects().Select(Path.GetFileNameWithoutExtension).ToList();

        Assert.Contains("Sales.Api", names);
        Assert.Contains("Web.Bff", names);
        Assert.True(names.Count >= 7, $"Found only {string.Join(", ", names)}.");
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void Every_host_references_the_observability_building_block(string project)
    {
        var csproj = File.ReadAllText(Path.Combine(BackendRoot, project));

        Assert.Matches(@"<ProjectReference\s+Include=""[^""]*\\BB\.Observability\\BB\.Observability\.csproj""", csproj);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void Every_host_assembly_uses_the_observability_building_block(string project)
    {
        var assembly = Assembly.Load(Path.GetFileNameWithoutExtension(project));

        Assert.Contains(assembly.GetReferencedAssemblies(), reference => reference.Name == BuildingBlock);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void Every_host_program_adds_and_uses_platform_observability(string project)
    {
        var program = ProgramSource(project);

        Assert.Matches(@"\.AddPlatformObservability\(\s*""[a-z][a-z0-9-]*""\s*\)", program);
        Assert.Contains(".UsePlatformObservability()", program);
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void No_host_program_sets_up_problem_details_or_exception_handling_itself(string project)
    {
        var program = WithoutComments(ProgramSource(project));

        Assert.DoesNotMatch(@"\bAddProblemDetails\s*\(", program);
        Assert.DoesNotMatch(@"\bUseExceptionHandler\s*\(", program);
        Assert.DoesNotMatch(@"\bUseStatusCodePages\s*\(", program);
        Assert.DoesNotMatch(@"\bUseDeveloperExceptionPage\s*\(", program);
    }

    [Fact]
    public void Only_the_building_block_references_serilog_or_elastic_packages()
    {
        var offenders = AllProjects()
            .Where(project => Path.GetFileNameWithoutExtension(project) != BuildingBlock)
            .Where(project => LoggingPackageReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative)
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Only_the_building_block_compiles_against_serilog_or_elastic()
    {
        var productAssemblies = AllProjects()
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name != BuildingBlock && !name!.EndsWith("Tests", StringComparison.Ordinal))
            .Select(name => TryLoad(name!))
            .OfType<Assembly>()
            .ToList();
        Assert.NotEmpty(productAssemblies);

        var offenders = productAssemblies
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name!.StartsWith("Serilog", StringComparison.Ordinal)
                    || reference.Name.StartsWith("Elastic.", StringComparison.Ordinal))
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"))
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>The hosts: every <c>*.Api</c> project and the gateway.</summary>
    private static IEnumerable<string> HostProjects() =>
        AllProjects().Where(project =>
        {
            var name = Path.GetFileNameWithoutExtension(project);
            return name.EndsWith(".Api", StringComparison.Ordinal) || name == "Web.Bff";
        });

    private static IEnumerable<string> AllProjects() =>
        Directory.EnumerateFiles(BackendRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal);

    private static string ProgramSource(string project)
    {
        var program = Path.Combine(Path.GetDirectoryName(Path.Combine(BackendRoot, project))!, "Program.cs");
        Assert.True(File.Exists(program), $"{project} has no Program.cs.");
        return File.ReadAllText(program);
    }

    private static string WithoutComments(string source) => Comments().Replace(source, string.Empty);

    private static Assembly? TryLoad(string name)
    {
        try
        {
            return Assembly.Load(name);
        }
        catch (FileNotFoundException)
        {
            // A project this test project does not reference (not built next to it): the csproj check covers it.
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

    [GeneratedRegex(@"<PackageReference\s+Include=""(Serilog|Elastic\.)", RegexOptions.IgnoreCase)]
    private static partial Regex LoggingPackageReference();

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
