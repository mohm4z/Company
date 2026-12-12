using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A sensitive value does not leave the service by a second road (F-027): not through a copy in a plain variable,
/// not through what a branch hands back, and not through the input of a called case. The publication refuses such a
/// definition with WF013; the engine is the last door for a version published before the rule.
/// </summary>
public sealed class SensitiveCopyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

    private const string Start = """{ "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } }""";
    private const string Done = """{ "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }""";
    private const string Sent = """{ "code": "SENT", "from": "SEND", "to": "DONE", "trigger": "jobCompleted", "order": 1 }""";

    private static string Send(string reference) => $$"""
        { "code": "SEND", "kind": "job", "name": { "en": "Send", "ar": "إرسال" },
          "job": { "type": "buying.send", "input": { "text": { "$": "{{reference}}" } } } }
        """;

    private static string Document(string steps, string transitions) => $$"""
        {
          "schemaVersion": 1,
          "key": "buying.secret",
          "owner": "buying",
          "name": { "en": "Secret", "ar": "سر" },
          "variables": {
            "note": { "type": "string" },
            "secret": { "type": "string", "sensitive": true },
            "vault": { "type": "string", "sensitive": true }
          },
          "steps": [ {{Start}}, {{steps}}, {{Done}} ],
          "transitions": [ {{transitions}} ]
        }
        """;

    /// <summary>A job that sends the plain note, after an effect that copies the secret into <paramref name="target"/>.</summary>
    private static string Copying(string target) => Document(
        Send("vars.note"),
        $$"""
        { "code": "BEGIN", "from": "START", "to": "SEND", "trigger": "automatic", "order": 1,
          "effects": [ { "do": "setVariables", "set": { "{{target}}": { "$": "vars.secret" } } } ] },
        {{Sent}}
        """);

    private static string Forked(string reference) => Document(
        $$"""
        { "code": "SPLIT", "kind": "fork", "name": { "en": "Split", "ar": "تفريع" },
          "branches": [ { "code": "A", "start": "A_END", "outputs": ["secret", "note"] }, { "code": "B", "start": "B_END" } ], "join": "all" },
        { "code": "A_END", "kind": "end", "name": { "en": "End of A", "ar": "نهاية أ" }, "outcome": "DONE" },
        { "code": "B_END", "kind": "end", "name": { "en": "End of B", "ar": "نهاية ب" }, "outcome": "DONE" },
        {{Send(reference)}}
        """,
        $$"""
        { "code": "BEGIN", "from": "START", "to": "SPLIT", "trigger": "automatic", "order": 1 },
        { "code": "JOINED", "from": "SPLIT", "to": "SEND", "trigger": "joined", "order": 1 },
        {{Sent}}
        """);

    private static string Calling(string reference) => Document(
        $$"""
        { "code": "CHECK", "kind": "call", "name": { "en": "Check", "ar": "فحص" },
          "call": { "definition": "buying.vendor-check", "input": { "vendor": { "$": "{{reference}}" } } } }
        """,
        """
        { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
        { "code": "CHECKED", "from": "CHECK", "to": "DONE", "trigger": "joined", "order": 1 }
        """);

    [Fact]
    public void A_sensitive_value_is_copied_only_into_a_variable_that_is_sensitive_too()
    {
        Assert.Contains(Findings(Copying("note")), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("set", StringComparison.Ordinal));
        Assert.DoesNotContain(Findings(Copying("vault")), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void What_a_branch_hands_back_keeps_its_secrecy()
    {
        Assert.Contains(Findings(Forked("branches.A.secret")), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("input", StringComparison.Ordinal));
        Assert.DoesNotContain(Findings(Forked("branches.A.note")), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void A_sensitive_value_in_the_input_of_a_called_case_is_refused_at_publication()
    {
        var catalog = ValidationCatalog.Empty with { PublishedDefinitionKeys = ["buying.vendor-check"] };

        Assert.Contains(Findings(Calling("vars.secret"), catalog), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("call", StringComparison.Ordinal));
        Assert.DoesNotContain(Findings(Calling("vars.note"), catalog), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void The_engine_refuses_the_copy_for_a_version_published_before_the_rule()
    {
        // Before: the copy went through and the job carried the secret out in its input.
        var refused = Begin(Copying("note"));
        var refusal = Assert.Single(refused.Errors);
        Assert.Contains("A sensitive value is not copied into the variable 'note'.", refusal.Message, StringComparison.Ordinal);

        var kept = Begin(Copying("vault"));
        Assert.True(kept.IsSuccess, string.Join("; ", kept.Errors));
        Assert.Equal("""{"text":"plain"}""", Assert.Single(kept.Value.Jobs).Input);
    }

    private static IReadOnlyList<ValidationFinding> Findings(string document, ValidationCatalog? catalog = null)
    {
        var parsed = DefinitionParser.Parse(document);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        return DefinitionValidator.Validate(parsed.Document!, catalog ?? ValidationCatalog.Empty).Findings;
    }

    /// <summary>Starts a case on a document the validator was not asked about: a version published before its rules.</summary>
    private static BB.Domain.Result<CaseWork> Begin(string document)
    {
        var parsed = DefinitionParser.Parse(document);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var pinned = new PinnedDefinition(Guid.NewGuid(), 1, new CompiledDefinition(parsed.Document!));
        var context = new EngineContext
        {
            Definition = pinned.Compiled,
            DefinitionId = pinned.Id,
            DefinitionVersion = pinned.Version,
            Now = Now,
            Pinned = new Dictionary<Guid, PinnedDefinition> { [pinned.Id] = pinned },
        };
        var variables = OrderedMap<DataValue>.Empty.Set("note", DataValue.Of("plain")).Set("secret", DataValue.Of("s3cr3t"));
        return CaseEngine.Start(context, new StartRequest("K-1", "*", variables, null));
    }
}
