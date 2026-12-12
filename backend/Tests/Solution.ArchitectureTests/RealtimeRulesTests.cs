using System.Reflection;
using System.Text.RegularExpressions;

namespace Solution.ArchitectureTests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md decision D5: business services never reference SignalR. They send thin changes through
/// their outbox with <c>Platform.Notification.Client</c>; only the Notification service hosts a hub. Domain and
/// Application layers see only the <c>IRealtimeNotifier</c> port (BB.Application), never the client package.
/// </summary>
public partial class RealtimeRulesTests
{
    private static readonly string BackendRoot = FindBackendRoot();

    [Fact]
    public void Only_notification_references_signalr()
    {
        var projects = AllProjects().Where(project => !MayUseSignalR(Path.GetFileNameWithoutExtension(project))).ToList();
        Assert.Contains(projects, project => project.EndsWith("Platform.Notification.Client.csproj", StringComparison.Ordinal));

        var projectOffenders = projects
            .Where(project => SignalRReference().IsMatch(File.ReadAllText(project)))
            .Select(Relative);
        var assemblyOffenders = projects
            .Select(project => TryLoad(Path.GetFileNameWithoutExtension(project)))
            .OfType<Assembly>()
            .SelectMany(assembly => assembly.GetReferencedAssemblies()
                .Where(reference => reference.Name!.StartsWith("Microsoft.AspNetCore.SignalR", StringComparison.Ordinal))
                .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}"));

        Assert.Empty(projectOffenders.Concat(assemblyOffenders));
    }

    [Fact]
    public void Domain_and_application_layers_see_only_the_realtime_port()
    {
        var layers = AllProjects()
            .Where(project => Path.GetFileNameWithoutExtension(project) is { } name
                && (name.EndsWith(".Domain", StringComparison.Ordinal) || name.EndsWith(".Application", StringComparison.Ordinal)))
            .ToList();
        var inventoryApplication = TryLoad("Inventory.Application");
        Assert.NotNull(inventoryApplication);
        Assert.Contains(inventoryApplication.GetReferencedAssemblies(), reference => reference.Name == "BB.Application");

        var offenders = layers
            .Where(project => File.ReadAllText(project).Contains("Platform.Notification.Client", StringComparison.Ordinal))
            .Select(Relative)
            .Concat(layers
                .Select(project => TryLoad(Path.GetFileNameWithoutExtension(project)))
                .OfType<Assembly>()
                .SelectMany(assembly => assembly.GetReferencedAssemblies()
                    .Where(reference => reference.Name is "Platform.Notification.Client" or "Notification.Contracts")
                    .Select(reference => $"{assembly.GetName().Name} -> {reference.Name}")));

        Assert.Empty(offenders);
    }

    /// <summary>The Notification service itself and tests (which use the SignalR client).</summary>
    private static bool MayUseSignalR(string name) =>
        name.StartsWith("Notification.", StringComparison.Ordinal) || name.EndsWith("Tests", StringComparison.Ordinal);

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

    [GeneratedRegex(@"<PackageReference\s+Include=""Microsoft\.AspNetCore\.SignalR", RegexOptions.IgnoreCase)]
    private static partial Regex SignalRReference();
}
