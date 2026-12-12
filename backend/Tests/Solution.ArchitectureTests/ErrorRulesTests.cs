using System.Reflection;
using System.Text.RegularExpressions;
using BB.Domain;

namespace Solution.ArchitectureTests;

/// <summary>
/// Constitution 5.4 / 5.6 and docs/plans/ERROR-HANDLING-PLAN.md §11 (switched on in phase E4): every error comes from a
/// catalog definition, and no endpoint builds a Problem Details answer by hand. Source files are read from disk, so a new
/// service is checked without changing this file. Test projects are not checked by the answer rule (they imitate
/// servers); they may make test-only definitions, but never type a code.
/// </summary>
public sealed partial class ErrorRulesTests
{
    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", ".git"];

    /// <summary>
    /// Files that may type a numbered code or build an <see cref="ErrorCode"/> outside the generated definitions: the
    /// catalog tool writes and checks the code format itself (backend/Tools/ErrorCatalog), and its tests feed it codes.
    /// </summary>
    private static readonly (string Path, string Reason)[] CodeFormatOwners =
    [
        ("Tools/ErrorCatalog/", "The tool allocates, writes and validates numbered codes: it must spell them."),
        ("Tests/ErrorCatalog.Tests/", "The tool's own tests feed it catalogs with codes, valid and invalid."),
    ];

    /// <summary>
    /// The only places outside <c>BB.Web</c> / <c>BB.Observability</c> that write a problem (or a bare error status) by
    /// hand, each with its reason. <c>StandardBuilder</c>: the file must build its body with
    /// <c>ErrorProblems.Create(...)</c>, the one shape of Constitution 5.6, because its host has no <c>BB.Web</c>.
    /// </summary>
    private static readonly (string Path, string Reason, bool StandardBuilder)[] HandMadeAnswers =
    [
        ("BFF/Web.Bff/Errors/BffProblems.cs", "Web.Bff has no BB.Web: its PlatformProblems.Of over ErrorProblems.Create.", true),
        ("BFF/Web.Bff/Routes/ProxyErrorMiddleware.cs", "The proxy's 503 is written to the response of a YARP route (no endpoint result).", true),
        ("Platform/Authorization/src/Platform.Authorization.Client/Endpoints/MePermissionsEndpoint.cs",
            "A client package mapped into business hosts; it does not reference BB.Web.", true),
        ("Platform/Integration/src/Integration.Infrastructure/Inbound/GatewayProblems.cs",
            "Integration.Gateway has no BB.Web: the partner answers (Constitution 6.1) over ErrorProblems.Create.", true),
        ("Platform/Integration/src/Platform.Integration.Client/IntegrationResultHttpExtensions.cs",
            "A client package for business hosts; it adds the call's outcome and call id to the standard answer.", true),
        ("BuildingBlocks/BB.Grpc/Server/GrpcPortGuard.cs",
            "A bare 404 for HTTP/1 on the gRPC port; the status-code pages give it SYS-PLT-0010.", false),
        ("Platform/Identity/src/Identity.Api/OpenIdConnect/SessionCookie.cs",
            "Cookie authentication events answer a bare 401 / 403; the status-code pages give them SEC-PLT-0001 / 0002.", false),
        ("Platform/Identity/src/Identity.Api/Endpoints/Connect/ConnectEndpoints.cs",
            "OpenID Connect protocol answers (Forbid → OpenIddict's RFC 6749 error shape), not API problems.", false),
        ("Tools/MockPartner/", "Imitates a third party's own API and its own error answers (not one of our services).", false),
    ];

    [Fact]
    public void Errors_come_only_from_catalog_definitions()
    {
        // The compiler is the main guard: Error has no public constructor, no string factory and no public setter for
        // its code, kind or name, so outside BB.Domain only a generated ErrorCode's ToError(...) makes one (plan D8).
        Assert.Empty(typeof(Error).GetConstructors());
        Assert.DoesNotContain(typeof(Error).GetMethods(BindingFlags.Public | BindingFlags.Static), method => method.ReturnType == typeof(Error));
        foreach (var property in new[] { nameof(Error.Code), nameof(Error.Type), nameof(Error.Name) })
        {
            Assert.False(typeof(Error).GetProperty(property)!.SetMethod!.IsPublic, $"Error.{property} must not be settable outside BB.Domain.");
        }

        var problems = new List<string>();
        foreach (var file in SourceFiles())
        {
            var path = Relative(file);
            if (path.EndsWith(".g.cs", StringComparison.Ordinal) || CodeFormatOwners.Any(owner => path.StartsWith(owner.Path, StringComparison.Ordinal)))
            {
                continue;
            }

            var source = WithoutComments(File.ReadAllText(file));
            foreach (Match match in CodeLiteral().Matches(source))
            {
                problems.Add($"{path}: the code {match.Value} is typed; use the generated definition's .Code");
            }

            if (StringFactory().IsMatch(source))
            {
                problems.Add($"{path}: a string factory Error.<Kind>(\"...\"); use a catalog definition's ToError()");
            }

            // A definition is generated from a catalog; only tests may make a test-only one (BB.Domain declares the type).
            if (!IsTestProject(path) && !path.StartsWith("BuildingBlocks/BB.Domain/", StringComparison.Ordinal) && NewErrorCode().IsMatch(source))
            {
                problems.Add($"{path}: new ErrorCode(...) outside the generated files; add the code to the owner's catalog with the tool");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void No_hand_made_problem_answers()
    {
        var problems = new List<string>();
        foreach (var file in SourceFiles())
        {
            var path = Relative(file);
            if (IsTestProject(path)
                || path.StartsWith("BuildingBlocks/BB.Web/", StringComparison.Ordinal)
                || path.StartsWith("BuildingBlocks/BB.Observability/", StringComparison.Ordinal)
                || HandMadeAnswers.Any(entry => path.StartsWith(entry.Path, StringComparison.Ordinal)))
            {
                continue;
            }

            var source = WithoutComments(File.ReadAllText(file));
            foreach (Match match in HandMadeAnswer().Matches(source))
            {
                problems.Add($"{path}: '{match.Value.Trim()}'; answer with result.ToProblem() or PlatformProblems (Constitution 5.6)");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_allowed_hand_made_answer_still_exists_and_keeps_its_reason()
    {
        foreach (var (path, reason, standardBuilder) in HandMadeAnswers)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), path);
            var full = Path.Combine(SourceTree.BackendRoot, path);
            Assert.True(File.Exists(full) || Directory.Exists(full), $"{path} is allowed but no longer exists: remove it from the list.");
            if (standardBuilder)
            {
                Assert.Contains("ErrorProblems.Create(", File.ReadAllText(full), StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_rules_see_the_whole_backend()
    {
        var files = SourceFiles().Select(Relative).ToList();

        Assert.Contains("Platform/Workflow/src/Workflow.Domain/WorkflowErrors.cs", files);
        Assert.Contains("Platform/Integration/src/Integration.Domain/Partners/PartnerErrors.cs", files);
        Assert.Contains("Services/Sales/src/Sales.Domain/Customers/CustomerErrors.cs", files);
    }

    private static bool IsTestProject(string path) =>
        path.StartsWith("Tests/", StringComparison.Ordinal) || path.Contains("/tests/", StringComparison.Ordinal);

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(SourceTree.BackendRoot, "*.cs", SearchOption.AllDirectories)
            .Where(file => !Relative(file).Split('/').Any(part => SkippedFolders.Contains(part, StringComparer.OrdinalIgnoreCase)));

    private static string Relative(string file) => Path.GetRelativePath(SourceTree.BackendRoot, file).Replace('\\', '/');

    /// <summary>The source without <c>//</c> and <c>/* */</c> comments (a comment may show an answer as an example).</summary>
    private static string WithoutComments(string source) => LineComment().Replace(BlockComment().Replace(source, string.Empty), string.Empty);

    [GeneratedRegex(@"""(VAL|BUS|SEC|INT|SYS)-[A-Z]{3}-[0-9]{4}""")]
    private static partial Regex CodeLiteral();

    [GeneratedRegex(@"(?<![\w.])Error\.(Validation|NotFound|Conflict|Unprocessable|Unavailable|Forbidden)\s*\(")]
    private static partial Regex StringFactory();

    [GeneratedRegex(@"\bnew\s+(global::)?(BB\.Domain\.)?ErrorCode\s*\(")]
    private static partial Regex NewErrorCode();

    [GeneratedRegex(
        @"\b(Typed)?Results\.(Problem|ValidationProblem|StatusCode|BadRequest|NotFound|Conflict|Unauthorized|Forbid|UnprocessableEntity|InternalServerError)\s*\("
        + @"|\bnew\s+(Http)?(Validation)?ProblemDetails\b|\bnew\s+ProblemDetailsContext\b"
        + @"|\.StatusCode\s*=\s*(StatusCodes\.Status[45]\d\d|[45]\d\d)\b")]
    private static partial Regex HandMadeAnswer();

    [GeneratedRegex(@"(?<!:)//.*$", RegexOptions.Multiline)]
    private static partial Regex LineComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();
}
