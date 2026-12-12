using System.Reflection;
using System.Text.RegularExpressions;
using BB.Domain;

namespace Solution.ArchitectureTests;

/// <summary>
/// Constitution 5.4 / 5.6 / 5.7 and docs/plans/ERROR-HANDLING-PLAN.md §11 (switched on in phases E4 and E5): every error
/// comes from a catalog definition, no endpoint builds a Problem Details answer by hand, and no service catches every
/// exception outside the boundaries listed with their reason. Source files are read from disk, so a new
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

    /// <summary>
    /// The only catch-alls in service projects (<c>Services/</c>, <c>Platform/</c>, <c>BFF/</c>, tests excepted), with how
    /// many each file has and why (Constitution 5.7, plan §7, §11). A catch-all is a bare <c>catch</c>, or
    /// <c>catch (Exception …)</c> whose <c>when</c> filter does not name the specific exception types
    /// (<c>when (e is FormatException or JsonException)</c>, also as one <c>&amp;&amp;</c> part of the filter). Every other
    /// failure is handled once by a building block (HTTP, gRPC, Kafka inbox, job runs). These are boundaries of their own: a
    /// hosted loop that must outlive one failed pass, a call into a partner's connector code, a log write that must not
    /// undo what already happened, or a filter whose predicate names the specific exceptions.
    /// </summary>
    private static readonly (string Path, int Count, string Reason)[] CatchAlls =
    [
        ("BFF/Web.Bff/Auth/AuthCookies.cs", 1,
            "IsKeyRingUnavailable(ex) names the specific failures (RedisException, TimeoutException, also as inner exceptions) of the Data Protection key ring."),
        ("BFF/Web.Bff/Auth/AuthEndpoints.cs", 1, "AuthCookies.IsKeyRingUnavailable(ex): the key ring's Redis or timeout failure becomes the BFF's 503."),
        ("BFF/Web.Bff/Auth/RefreshCoordinator.cs", 3, "IsRedisFailure(ex) is 'ex is RedisException or RedisTimeoutException': the refresh falls back to the local lock."),
        ("Platform/Audit/src/Audit.Infrastructure/BackgroundJobs/AuditRetentionJob.cs", 1,
            "A BackgroundService pass (01 §2.1, a recorded platform difference): BackgroundRun.Fail logs it once with an error id; the next interval runs."),
        ("Platform/Authorization/src/AuthZ.Api/Snapshots/SnapshotReconciler.cs", 1,
            "A start-up BackgroundService pass: BackgroundRun.Fail logs it once with an error id; the next start checks again."),
        ("Platform/Authorization/src/Platform.Authorization.Client/Cache/SnapshotConsumer.cs", 1,
            "The permission snapshot reader's loop (no inbox: it changes no data) must restart after any failure, or the cache goes stale."),
        ("Platform/Integration/src/Integration.Infrastructure/Async/AsyncInvoker.cs", 2,
            "The outbound-integration boundary (plan §7): a crash of the partner's connector code becomes outcome Unavailable with an error id; a failed calls-log write must not undo the call."),
        ("Platform/Integration/src/Integration.Infrastructure/Async/AsyncRequestPump.cs", 2,
            "The async request pump's hosted loop: one crashed request keeps its lease and comes back, one failed pass is retried; neither may stop the pump."),
        ("Platform/Integration/src/Integration.Infrastructure/Async/IntegrationBacklogMonitor.cs", 1, "A metrics gauge loop: a failed read must not stop the monitor."),
        ("Platform/Integration/src/Integration.Infrastructure/Connectors/ConnectionTestRunner.cs", 1,
            "Calls a partner's connector code (third-party boundary): any crash becomes outcome Unavailable, logged once with an error id."),
        ("Platform/Integration/src/Integration.Infrastructure/Inbound/InboundMapper.cs", 2,
            "Runs a partner's connector mapping (third-party boundary) and writes the calls log after the fact: a crash becomes a mapping failure, a log write failure must not undo it."),
        ("Platform/Integration/src/Integration.Infrastructure/Inbound/InboundPump.cs", 1, "The inbound pump's hosted loop: one failed pass must not stop it."),
        ("Platform/Integration/src/Integration.Infrastructure/Inbound/Queries/InboundQueryRunner.cs", 2,
            "Runs a partner query's connector code (third-party boundary): a crash becomes outcome Unavailable; a failed calls-log write must not change the partner's answer."),
        ("Platform/Integration/src/Integration.Infrastructure/Invocation/SyncInvoker.cs", 2,
            "The outbound-integration boundary (plan §7): a connector crash becomes outcome Unavailable with an error id (CallOutcomeErrors); a failed calls-log write must not undo the vendor call."),
        ("Platform/Notification/src/Notification.Api/Backplane/BackplaneResync.cs", 2,
            "SignalR sends to connections that may be gone: a failed resync is logged, the client reconnects and refetches on its own."),
        ("Platform/Notification/src/Notification.Api/Messaging/RealtimeDispatcher.cs", 1, "A SignalR push may fail for a vanished connection: logged, the dispatch reports Failed."),
        ("Platform/Notification/src/Notification.Api/Messaging/Consumers/RealtimeChangesConsumer.cs", 1,
            "The realtime consumer's loop (no inbox, Constitution 3.5): it must restart after any failure, or pushes stop."),
        ("Platform/Notification/src/Notification.Api/Messaging/Consumers/RealtimeTopicManifestsConsumer.cs", 1,
            "The topic manifest reader's loop: it must restart after any failure, or subscriptions are refused."),
        ("Platform/Workflow/src/Workflow.Infrastructure/Messaging/WorkflowCommandsConsumer.cs", 1,
            "IsContention(error) names the specific failures (DbUpdateConcurrencyException, ORA-00060/30006/20041, the open-slot unique index); others reach the inbox's handler."),
        ("Platform/Workflow/src/Workflow.Infrastructure/Workers/WorkflowMetricsCollector.cs", 1, "A metrics gauge loop: a failed read must not stop the collector."),
        ("Platform/Workflow/src/Workflow.Infrastructure/Workers/WorkflowWorker.cs", 2,
            "The workflow worker's rounds (01 §2.1): a failed timer is logged once with an error id and postponed with SYS-PLT-0001 and that id; a failed round must not stop the next."),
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
    public void No_catch_all_in_services()
    {
        var problems = new List<string>();
        foreach (var file in SourceFiles())
        {
            var path = Relative(file);
            if (!IsServiceProject(path) || path.EndsWith(".g.cs", StringComparison.Ordinal))
            {
                continue;
            }

            var found = CatchAllsIn(WithoutComments(File.ReadAllText(file))).ToList();
            var allowed = CatchAlls.Where(entry => entry.Path == path).Select(entry => entry.Count).FirstOrDefault();
            if (found.Count != allowed)
            {
                problems.Add(found.Count > allowed
                    ? $"{path}: {found.Count} catch-all(s) ({string.Join("; ", found)}), {allowed} allowed. Catch the specific exception "
                        + "(catch (Exception e) when (e is X or Y) and turn it into a catalog error), or let the building block's handler take it (Constitution 5.7)."
                    : $"{path}: {found.Count} catch-all(s), the list allows {allowed}: lower its count in CatchAlls.");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_allowed_catch_all_still_exists_and_keeps_its_reason()
    {
        Assert.Equal(CatchAlls.Length, CatchAlls.Select(entry => entry.Path).Distinct(StringComparer.Ordinal).Count());
        foreach (var (path, count, reason) in CatchAlls)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason), path);
            Assert.True(count > 0, path);
            Assert.True(IsServiceProject(path), $"{path} is not in a service project: it needs no entry.");
            Assert.True(File.Exists(Path.Combine(SourceTree.BackendRoot, path)), $"{path} is allowed but no longer exists: remove it from the list.");
        }
    }

    [Theory]
    [InlineData("try { } catch { }", 1)]
    [InlineData("try { } catch (Exception) { }", 1)]
    [InlineData("try { } catch (System.Exception e) { }", 1)]
    [InlineData("try { } catch (Exception e) when (e is not OperationCanceledException) { }", 1)]
    [InlineData("try { } catch (Exception e) when (!token.IsCancellationRequested) { }", 1)]
    [InlineData("try { } catch (Exception e) when (e is Exception) { }", 1)]
    [InlineData("try { } catch (Exception e) when (e is FormatException or JsonException) { }", 0)]
    [InlineData("try { } catch (Exception e) when ((e is HttpRequestException or JsonException)\n && !token.IsCancellationRequested) { }", 0)]
    [InlineData("try { } catch (DbUpdateConcurrencyException) { } catch (OperationCanceledException) when (stop) { }", 0)]
    public void The_catch_all_rule_tells_a_catch_all_from_a_specific_catch(string source, int catchAlls) =>
        Assert.Equal(catchAlls, CatchAllsIn(source).Count());

    [Fact]
    public void The_rules_see_the_whole_backend()
    {
        var files = SourceFiles().Select(Relative).ToList();

        Assert.Contains("Platform/Workflow/src/Workflow.Domain/WorkflowErrors.cs", files);
        Assert.Contains("Platform/Integration/src/Integration.Domain/Partners/PartnerErrors.cs", files);
        Assert.Contains("Services/Sales/src/Sales.Domain/Customers/CustomerErrors.cs", files);
    }

    /// <summary>A service, platform service or BFF project (not a building block, a tool or a test).</summary>
    private static bool IsServiceProject(string path) =>
        (path.StartsWith("Services/", StringComparison.Ordinal) || path.StartsWith("Platform/", StringComparison.Ordinal) || path.StartsWith("BFF/", StringComparison.Ordinal))
        && !IsTestProject(path);

    /// <summary>
    /// Each catch-all of <paramref name="source"/> (comments removed), as its declaration and filter: a bare <c>catch</c>, or
    /// <c>catch (Exception …)</c> without a filter that names specific types (see <see cref="CatchAlls"/>).
    /// </summary>
    private static IEnumerable<string> CatchAllsIn(string source)
    {
        foreach (Match match in CatchKeyword().Matches(source))
        {
            var at = SkipSpace(source, match.Index + match.Length);
            string? type = null;
            if (at < source.Length && source[at] == '(')
            {
                (var declaration, at) = Balanced(source, at);
                type = declaration.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            }

            if (type is not (null or "Exception" or "System.Exception"))
            {
                continue;
            }

            at = SkipSpace(source, at);
            string? filter = null;
            if (source.AsSpan(at).StartsWith("when", StringComparison.Ordinal))
            {
                at = SkipSpace(source, at + 4);
                if (at < source.Length && source[at] == '(')
                {
                    filter = Balanced(source, at).Inner;
                }
            }

            if (filter is not null && NamesSpecificTypes(filter))
            {
                continue;
            }

            yield return $"catch{(type is null ? string.Empty : $" ({type})")}{(filter is null ? string.Empty : $" when ({Regex.Replace(filter, @"\s+", " ").Trim()})")}";
        }
    }

    /// <summary>True when the filter, or one of its top-level <c>&amp;&amp;</c> parts, is <c>e is X [or Y …]</c> with no base <c>Exception</c>.</summary>
    private static bool NamesSpecificTypes(string filter)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < filter.Length; i++)
        {
            depth += filter[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0 && i + 1 < filter.Length && filter[i] == '&' && filter[i + 1] == '&')
            {
                parts.Add(filter[start..i]);
                start = i + 2;
                i++;
            }
        }

        parts.Add(filter[start..]);
        return parts.Select(Unwrap).Any(part => SpecificTypeTest().IsMatch(part) && !BaseExceptionType().IsMatch(part));
    }

    private static string Unwrap(string part)
    {
        var text = part.Trim();
        while (text.StartsWith('(') && Balanced(text, 0).End == text.Length)
        {
            text = text[1..^1].Trim();
        }

        return text;
    }

    private static int SkipSpace(string source, int at)
    {
        while (at < source.Length && char.IsWhiteSpace(source[at]))
        {
            at++;
        }

        return at;
    }

    /// <summary>The text inside the parenthesis that opens at <paramref name="open"/>, and the index after its close.</summary>
    private static (string Inner, int End) Balanced(string source, int open)
    {
        var depth = 0;
        for (var i = open; i < source.Length; i++)
        {
            depth += source[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return (source[(open + 1)..i], i + 1);
            }
        }

        return (source[(open + 1)..], source.Length);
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

    [GeneratedRegex(@"\bcatch\b")]
    private static partial Regex CatchKeyword();

    [GeneratedRegex(@"^\w+\s+is\s+[A-Za-z_][\w.]*(\s+or\s+[A-Za-z_][\w.]*)*$", RegexOptions.Singleline)]
    private static partial Regex SpecificTypeTest();

    [GeneratedRegex(@"\b(is|or)\s+(System\.)?Exception\b")]
    private static partial Regex BaseExceptionType();

    [GeneratedRegex(@"(?<!:)//.*$", RegexOptions.Multiline)]
    private static partial Regex LineComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();
}
