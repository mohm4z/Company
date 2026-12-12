using System.Reflection;

namespace AuthZ.ArchitectureTests;

/// <summary>
/// The layering rules of backend/README.md, checked on the compiled assemblies: what each Authorization layer, and the
/// client library every other service uses, may reference.
/// </summary>
public class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(Domain.Roles.Role).Assembly;
    private static readonly Assembly Contracts = typeof(Contracts.Topics).Assembly;
    private static readonly Assembly Application = typeof(Application.DependencyInjection).Assembly;
    private static readonly Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly Api = typeof(Api.Permissions.AuthorizationPermissions).Assembly;
    private static readonly Assembly Client = typeof(Platform.Authorization.Client.Manifest.PermissionsRegistry).Assembly;

    private static readonly string[] OtherServices = ["Sales.", "Inventory.", "Payments.", "Identity.", "Audit.", "Workflow."];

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
        || Starts(name, "Confluent");

    [Fact]
    public void Domain_references_only_the_domain_building_block() =>
        Assert.DoesNotContain(References(Domain), name =>
            ((Starts(name, "AuthZ.") || Starts(name, "BB.")) && name != "BB.Domain") || IsFramework(name));

    [Fact]
    public void Contracts_reference_nothing_of_ours() =>
        Assert.DoesNotContain(References(Contracts), name => Starts(name, "AuthZ.") || Starts(name, "BB.") || Starts(name, "Platform."));

    [Fact]
    public void Application_does_not_know_infrastructure_or_web() =>
        Assert.DoesNotContain(References(Application), name =>
            name is "AuthZ.Infrastructure" or "AuthZ.Api" or "BB.Infrastructure" or "BB.Messaging" or "BB.Web"
            || Starts(name, "Platform.") || IsFramework(name));

    [Fact]
    public void Infrastructure_does_not_know_the_api() =>
        Assert.DoesNotContain("AuthZ.Api", References(Infrastructure));

    [Theory]
    [MemberData(nameof(AllLayers))]
    public void Other_services_are_reached_only_through_their_contracts(string layer) =>
        Assert.DoesNotContain(References(Layer(layer)), name =>
            OtherServices.Any(prefix => Starts(name, prefix)) && !name.EndsWith(".Contracts", StringComparison.Ordinal));

    [Fact]
    public void The_client_library_exposes_only_the_contracts_of_the_service()
    {
        var references = References(Client);

        Assert.Contains("AuthZ.Contracts", references);
        Assert.DoesNotContain(references, name =>
            name is "AuthZ.Domain" or "AuthZ.Application" or "AuthZ.Infrastructure" or "AuthZ.Api"
            || OtherServices.Any(prefix => Starts(name, prefix)) || Starts(name, "Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void Handlers_live_in_the_application_layer_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Infrastructure, Api }.SelectMany(a => a.GetTypes()),
            t => t.Name.EndsWith("CommandHandler", StringComparison.Ordinal) || t.Name.EndsWith("QueryHandler", StringComparison.Ordinal));
}
