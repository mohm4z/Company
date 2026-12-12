using System.Reflection;

namespace Inventory.ArchitectureTests;

/// <summary>
/// The layering rules of backend/README.md (round-3 C-01, as in AuthZ and Identity), checked on the compiled assemblies:
/// what each Inventory layer may reference. Breaking a layer boundary fails the build's test run.
/// </summary>
public class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(Domain.Warehouses.Warehouse).Assembly;
    private static readonly Assembly Contracts = typeof(Contracts.Topics).Assembly;
    private static readonly Assembly Application = typeof(Application.DependencyInjection).Assembly;
    private static readonly Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly Api = typeof(Api.Permissions.InventoryPermissionManifest).Assembly;

    private static readonly string[] OtherServices = ["Sales.", "Payments.", "Identity.", "AuthZ.", "Audit.", "Workflow."];

    public static TheoryData<string> AllLayers => ["Domain", "Contracts", "Application", "Infrastructure", "Api"];

    private static Assembly Layer(string name) => name switch
    {
        "Domain" => Domain,
        "Contracts" => Contracts,
        "Application" => Application,
        "Infrastructure" => Infrastructure,
        _ => Api,
    };

    private static IReadOnlyList<string> References(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(a => a.Name!)];

    private static bool Starts(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal);

    private static bool IsFramework(string name) =>
        Starts(name, "Microsoft.EntityFrameworkCore") || Starts(name, "Microsoft.AspNetCore") || Starts(name, "Oracle")
        || Starts(name, "Confluent") || Starts(name, "StackExchange.Redis") || Starts(name, "ZiggyCreatures");

    [Fact]
    public void Domain_references_only_the_domain_building_block() =>
        Assert.DoesNotContain(References(Domain), name =>
            ((Starts(name, "Inventory.") || Starts(name, "BB.") || Starts(name, "Platform.")) && name != "BB.Domain")
            || OtherServices.Any(prefix => Starts(name, prefix)) || IsFramework(name));

    [Fact]
    public void Contracts_reference_nothing_of_ours() =>
        Assert.DoesNotContain(References(Contracts), name =>
            Starts(name, "Inventory.") || Starts(name, "BB.") || Starts(name, "Platform.") || OtherServices.Any(prefix => Starts(name, prefix)));

    [Fact]
    public void Application_does_not_know_infrastructure_or_web() =>
        Assert.DoesNotContain(References(Application), name =>
            name is "Inventory.Infrastructure" or "Inventory.Api" or "BB.Infrastructure" or "BB.Messaging" or "BB.Web" or "BB.Caching"
            || Starts(name, "Platform.") || IsFramework(name));

    [Fact]
    public void Infrastructure_does_not_know_the_api() =>
        Assert.DoesNotContain(References(Infrastructure), name => name is "Inventory.Api" or "BB.Web");

    [Theory]
    [MemberData(nameof(AllLayers))]
    public void Other_services_are_reached_only_through_their_contracts(string layer) =>
        Assert.DoesNotContain(References(Layer(layer)), name =>
            OtherServices.Any(prefix => Starts(name, prefix)) && !name.EndsWith(".Contracts", StringComparison.Ordinal));

    [Fact]
    public void Handlers_live_in_the_application_layer_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Contracts, Infrastructure, Api }.SelectMany(a => a.GetTypes()),
            t => t.Name.EndsWith("CommandHandler", StringComparison.Ordinal) || t.Name.EndsWith("QueryHandler", StringComparison.Ordinal));

    [Fact]
    public void The_database_context_lives_in_infrastructure_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Contracts, Application, Api }.SelectMany(a => a.GetTypes()),
            t => t.Name.EndsWith("DbContext", StringComparison.Ordinal));

    [Fact]
    public void Domain_types_do_not_depend_on_outer_layers()
    {
        // The project reference rule above catches new references; this one also catches a type name used through
        // a building block (e.g. a domain type exposing an EF or HTTP type).
        var outer = new[] { "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "System.Net.Http" };
        var offenders = Domain.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(p => (Type: t, p.PropertyType)))
            .Where(x => outer.Any(ns => x.PropertyType.Namespace?.StartsWith(ns, StringComparison.Ordinal) == true))
            .Select(x => $"{x.Type.FullName}: {x.PropertyType.FullName}")
            .ToList();

        Assert.Empty(offenders);
    }
}
