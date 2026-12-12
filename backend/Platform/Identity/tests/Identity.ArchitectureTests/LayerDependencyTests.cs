using System.Reflection;

namespace Identity.ArchitectureTests;

/// <summary>
/// The layering rules of backend/README.md, checked on the compiled assemblies: what each Identity layer may reference.
/// </summary>
public class LayerDependencyTests
{
    private static readonly Assembly Domain = typeof(Domain.Users.User).Assembly;
    private static readonly Assembly Contracts = typeof(Contracts.Topics).Assembly;
    private static readonly Assembly Application = typeof(Application.DependencyInjection).Assembly;
    private static readonly Assembly Infrastructure = typeof(Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly Api = typeof(Api.OpenIdConnect.IdentityServerOptions).Assembly;

    private static readonly string[] OtherServices = ["Sales.", "Inventory.", "Payments.", "AuthZ.", "Audit.", "Workflow."];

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
        Starts(name, "Microsoft.EntityFrameworkCore") || Starts(name, "OpenIddict") || Starts(name, "Microsoft.AspNetCore") || Starts(name, "Oracle");

    [Fact]
    public void Domain_references_only_the_domain_building_block() =>
        Assert.DoesNotContain(References(Domain), name =>
            ((Starts(name, "Identity.") || Starts(name, "BB.")) && name != "BB.Domain") || IsFramework(name));

    [Fact]
    public void Contracts_reference_nothing_of_ours() =>
        Assert.DoesNotContain(References(Contracts), name => Starts(name, "Identity.") || Starts(name, "BB."));

    [Fact]
    public void Application_does_not_know_infrastructure_or_web() =>
        Assert.DoesNotContain(References(Application), name =>
            name is "Identity.Infrastructure" or "Identity.Api" or "BB.Infrastructure" or "BB.Messaging" or "BB.Web" || IsFramework(name));

    [Fact]
    public void Infrastructure_does_not_know_the_api() =>
        Assert.DoesNotContain("Identity.Api", References(Infrastructure));

    [Theory]
    [MemberData(nameof(AllLayers))]
    public void No_layer_references_another_service(string layer) =>
        // Another service is reached only through its published contracts (or the Platform.*.Client libraries).
        Assert.DoesNotContain(References(Layer(layer)), name =>
            OtherServices.Any(prefix => Starts(name, prefix)) && !name.EndsWith(".Contracts", StringComparison.Ordinal));

    [Fact]
    public void Handlers_live_in_the_application_layer_only() =>
        Assert.DoesNotContain(
            new[] { Domain, Infrastructure, Api }.SelectMany(a => a.GetTypes()),
            t => t.Name.EndsWith("CommandHandler", StringComparison.Ordinal) || t.Name.EndsWith("QueryHandler", StringComparison.Ordinal));
}
