using System.Reflection;

namespace Workflow.ArchitectureTests;

/// <summary>
/// The layering rules of backend/README.md and of docs/plans/WORKFLOW-PLAN.md §12.1, checked on the compiled assemblies and on
/// the project files: what each Workflow layer, and the client library the other services use, may reference. The
/// first test carries the name the plan gives it in §9 (invariant 15); the others are the rules every service has.
/// </summary>
public class LayerDependencyTests
{
    private const string Domain = WorkflowProjects.Domain;
    private const string Contracts = WorkflowProjects.Contracts;
    private const string Application = WorkflowProjects.Application;
    private const string Infrastructure = WorkflowProjects.Infrastructure;
    private const string Api = WorkflowProjects.Api;
    private const string Client = WorkflowProjects.Client;

    /// <summary>The business systems. No Workflow project knows them, not even through their contracts.</summary>
    private static readonly string[] BusinessSystems = ["Sales.", "Inventory.", "Payments."];

    /// <summary>The other platform services, reached only through a client package of the platform or their contracts.</summary>
    private static readonly string[] PlatformServices = ["Identity.", "AuthZ.", "Audit.", "Notification."];

    /// <summary>The project references of the plan's §12.1, with the audit client its §0 needs in the infrastructure.</summary>
    private static readonly Dictionary<string, string[]> PlannedProjectReferences = new()
    {
        [Domain] = ["BB.Domain"],
        [Contracts] = [],
        [Application] = [Domain, Contracts, "BB.Application"],
        [Infrastructure] = [Application, "BB.Infrastructure", "BB.Messaging", "Platform.Audit.Client"],
        [Api] = [Application, Infrastructure, "BB.Web", "BB.Security", "BB.Observability", "Platform.Authorization.Client", "Platform.Notification.Client"],
        [Client] = [Contracts, "BB.Application"],
    };

    public static TheoryData<string> AllProjects => [.. WorkflowProjects.All];

    private static IReadOnlyList<string> References(string project) => WorkflowProjects.References(project);

    private static bool Starts(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal);

    private static bool IsFramework(string name) =>
        Starts(name, "Microsoft.EntityFrameworkCore") || Starts(name, "Microsoft.AspNetCore") || Starts(name, "Oracle")
        || Starts(name, "Confluent") || Starts(name, "StackExchange.Redis") || Starts(name, "ZiggyCreatures");

    /// <summary>Each project file references exactly the projects the plan lists for its layer.</summary>
    [Theory]
    [MemberData(nameof(AllProjects))]
    public void layer_dependencies(string project) =>
        Assert.Equal(
            PlannedProjectReferences[project].Order(StringComparer.Ordinal),
            WorkflowProjects.ProjectReferences(project).Order(StringComparer.Ordinal));

    [Fact]
    public void Domain_references_only_the_domain_building_block() =>
        Assert.DoesNotContain(References(Domain), name =>
            ((Starts(name, "Workflow.") || Starts(name, "BB.")) && name != "BB.Domain") || Starts(name, "Platform.") || IsFramework(name));

    [Fact]
    public void Contracts_reference_nothing_of_ours() =>
        Assert.DoesNotContain(References(Contracts), name => Starts(name, "Workflow.") || Starts(name, "BB.") || Starts(name, "Platform."));

    [Fact]
    public void Application_does_not_know_infrastructure_or_web() =>
        Assert.DoesNotContain(References(Application), name =>
            name is "Workflow.Infrastructure" or "Workflow.Api" or "BB.Infrastructure" or "BB.Messaging" or "BB.Web"
            || Starts(name, "Platform.") || IsFramework(name));

    [Fact]
    public void Infrastructure_does_not_know_the_api() =>
        Assert.DoesNotContain("Workflow.Api", References(Infrastructure));

    [Theory]
    [MemberData(nameof(AllProjects))]
    public void No_project_knows_a_business_system(string project) =>
        Assert.DoesNotContain(References(project), name => BusinessSystems.Any(prefix => Starts(name, prefix)));

    [Theory]
    [MemberData(nameof(AllProjects))]
    public void Platform_services_are_reached_only_through_their_contracts(string project) =>
        Assert.DoesNotContain(References(project), name =>
            PlatformServices.Any(prefix => Starts(name, prefix)) && !name.EndsWith(".Contracts", StringComparison.Ordinal));

    [Fact]
    public void The_client_library_exposes_only_the_contracts_of_the_service()
    {
        // The csproj carries the contracts; the compiled library names them once its first type uses one.
        Assert.Contains(Contracts, WorkflowProjects.ProjectReferences(Client));
        Assert.DoesNotContain(References(Client), name =>
            name is "Workflow.Domain" or "Workflow.Application" or "Workflow.Infrastructure" or "Workflow.Api"
            || BusinessSystems.Concat(PlatformServices).Any(prefix => Starts(name, prefix))
            || Starts(name, "Platform.") || IsFramework(name));
    }

    [Fact]
    public void Handlers_live_in_the_application_layer_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Infrastructure, Api }.SelectMany(project => WorkflowProjects.Load(project).GetTypes()),
            t => t.Name.EndsWith("CommandHandler", StringComparison.Ordinal) || t.Name.EndsWith("QueryHandler", StringComparison.Ordinal));

    [Fact]
    public void The_database_context_lives_in_infrastructure_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Contracts, Application, Api, Client }.SelectMany(project => WorkflowProjects.Load(project).GetTypes()),
            t => t.Name.EndsWith("DbContext", StringComparison.Ordinal));

    [Fact]
    public void Domain_types_do_not_depend_on_outer_layers()
    {
        // The reference rule above catches new references; this one also catches a type name used through a building
        // block (a domain type that exposes an EF or HTTP type).
        var outer = new[] { "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "System.Net.Http" };
        var offenders = WorkflowProjects.Load(Domain).GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(p => (Type: t, p.PropertyType)))
            .Where(x => outer.Any(ns => x.PropertyType.Namespace?.StartsWith(ns, StringComparison.Ordinal) == true))
            .Select(x => $"{x.Type.FullName}: {x.PropertyType.FullName}")
            .ToList();

        Assert.Empty(offenders);
    }
}
