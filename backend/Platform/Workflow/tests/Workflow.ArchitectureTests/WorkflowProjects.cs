using System.Reflection;
using System.Text.RegularExpressions;

namespace Workflow.ArchitectureTests;

/// <summary>The six product projects of the service: their compiled assemblies and their files in the source tree.</summary>
internal static partial class WorkflowProjects
{
    public const string Domain = "Workflow.Domain";
    public const string Contracts = "Workflow.Contracts";
    public const string Application = "Workflow.Application";
    public const string Infrastructure = "Workflow.Infrastructure";
    public const string Api = "Workflow.Api";
    public const string Client = "Platform.Workflow.Client";

    public static readonly string[] All = [Domain, Contracts, Application, Infrastructure, Api, Client];

    private static readonly string BackendRoot = FindBackendRoot();

    /// <summary>The folder of the service, backend/Platform/Workflow: its <c>src</c> and <c>tests</c> hold every project.</summary>
    public static string ServiceRoot { get; } = Path.Combine(BackendRoot, "Platform", "Workflow");

    /// <summary>The folder that holds the six projects: backend/Platform/Workflow/src.</summary>
    public static string SourceRoot { get; } = Path.Combine(ServiceRoot, "src");

    /// <summary>The folder that holds one folder for each business service: backend/Services.</summary>
    public static string BusinessServicesRoot { get; } = Path.Combine(BackendRoot, "Services");

    /// <summary>Loaded by name, not through a type: a project may still be empty.</summary>
    public static Assembly Load(string project) => Assembly.Load(project);

    /// <summary>The assemblies the compiled project uses.</summary>
    public static IReadOnlyList<string> References(string project) =>
        [.. Load(project).GetReferencedAssemblies().Select(reference => reference.Name!)];

    public static string ProjectFile(string project) => Path.Combine(SourceRoot, project, project + ".csproj");

    /// <summary>The projects the csproj of <paramref name="project"/> references, by name.</summary>
    public static IReadOnlyList<string> ProjectReferences(string project) =>
        [.. ProjectReference().Matches(File.ReadAllText(ProjectFile(project))).Select(match => match.Groups["name"].Value)];

    /// <summary>The packages the csproj of <paramref name="project"/> references.</summary>
    public static IReadOnlyList<string> PackageReferences(string project) =>
        [.. PackageReference().Matches(File.ReadAllText(ProjectFile(project))).Select(match => match.Groups["name"].Value)];

    private static string FindBackendRoot()
    {
        // A build with --artifacts-path puts the test binaries outside the source tree; this variable then names it.
        if (Environment.GetEnvironmentVariable("COMPANY_BACKEND_ROOT") is { Length: > 0 } root)
        {
            return root;
        }

        // The root of the repository is the first folder above the test binaries that holds backend/Company.sln.
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var backend = Path.Combine(directory.FullName, "backend");
            if (File.Exists(Path.Combine(backend, "Company.sln")))
            {
                return backend;
            }
        }

        throw new InvalidOperationException("backend/Company.sln not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"<ProjectReference\s+Include=""(?:[^""]*[\\/])?(?<name>[^""\\/]+)\.csproj""")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"<PackageReference\s+Include=""(?<name>[^""]+)""")]
    private static partial Regex PackageReference();
}
