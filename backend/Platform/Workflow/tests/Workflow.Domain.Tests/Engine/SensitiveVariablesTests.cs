using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A variable declared <c>sensitive</c> never leaves the service (docs/WORKFLOW-PLAN.md §3.1, WF010, WF013): not in
/// the input of a job, not in a title, not through a copy in a plain variable, and not through what a branch or a
/// call hands back. The validator refuses such a definition; the engine is the last door for an older version.
/// </summary>
public sealed class SensitiveVariablesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);

    private const string Start = """{ "code": "START", "kind": "start", "name": { "en": "Start", "ar": "البداية" } }""";
    private const string Done = """{ "code": "DONE", "kind": "end", "name": { "en": "Done", "ar": "تم" }, "outcome": "DONE" }""";

    private static string Send(string reference) => $$"""
        { "code": "SEND", "kind": "job", "name": { "en": "Send", "ar": "إرسال" },
          "job": { "type": "buying.send", "input": { "text": { "$": "{{reference}}" } } } }
        """;

    private const string Sent = """{ "code": "SENT", "from": "SEND", "to": "DONE", "trigger": "jobCompleted", "order": 1 }""";

    private static string Document(string steps, string transitions, string header = "") => $$"""
        {
          "schemaVersion": 1,
          "key": "buying.secret",
          "owner": "buying",
          "name": { "en": "Secret", "ar": "سر" },
          {{header}}
          "variables": {
            "note": { "type": "string" },
            "secret": { "type": "string", "sensitive": true },
            "vault": { "type": "string", "sensitive": true }
          },
          "steps": [ {{Start}}, {{steps}}, {{Done}} ],
          "transitions": [ {{transitions}} ]
        }
        """;

    private static string JobOf(string reference, string effects = "") => Document(
        Send(reference),
        $$"""{ "code": "BEGIN", "from": "START", "to": "SEND", "trigger": "automatic", "order": 1 {{effects}} }, {{Sent}}""");

    private static string TaskTitled(string title, string header = "") => Document(
        $$"""
        { "code": "CHECK", "kind": "task", "name": { "en": "Check", "ar": "تدقيق" },
          "task": { "title": { "en": "{{title}}", "ar": "{{title}}" }, "actors": { "groups": ["CLERKS"] } } }
        """,
        """
        { "code": "BEGIN", "from": "START", "to": "CHECK", "trigger": "automatic", "order": 1 },
        { "code": "FINISH", "from": "CHECK", "to": "DONE", "trigger": "manual", "order": 1, "name": { "en": "Finish", "ar": "إنهاء" } }
        """,
        header);

    [Fact]
    public void A_sensitive_variable_in_the_input_of_a_job_is_refused()
    {
        Assert.Contains(Findings(JobOf("vars.secret")), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("input", StringComparison.Ordinal));
        Assert.DoesNotContain(Findings(JobOf("vars.note")), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void A_title_shows_a_plain_variable_or_the_business_key_and_nothing_else()
    {
        Assert.Contains(Findings(TaskTitled("Check {vars.secret}")), finding => finding.Code == ValidationCodes.WF010 && finding.Path.Contains("title", StringComparison.Ordinal));
        Assert.Contains(Findings(TaskTitled("Check {vars.unknown}")), finding => finding.Code == ValidationCodes.WF010);
        Assert.Contains(Findings(TaskTitled("Check {actor.id}")), finding => finding.Code == ValidationCodes.WF010);
        Assert.Contains(
            Findings(TaskTitled("Check", """ "caseTitle": { "en": "Case {vars.secret}", "ar": "حالة {vars.secret}" }, """)),
            finding => finding.Code == ValidationCodes.WF010 && finding.Path.Contains("caseTitle", StringComparison.Ordinal));

        Assert.DoesNotContain(
            Findings(TaskTitled("Check {vars.note} of {case.businessKey}", """ "caseTitle": { "en": "Case {case.businessKey}", "ar": "حالة {case.businessKey}" }, """)),
            finding => finding.Code == ValidationCodes.WF010);
    }

    [Fact]
    public void A_sensitive_value_is_copied_only_into_a_variable_that_is_sensitive_too()
    {
        var laundered = JobOf("vars.note", """, "effects": [ { "do": "setVariables", "set": { "note": { "$": "vars.secret" } } } ]""");
        var kept = JobOf("vars.note", """, "effects": [ { "do": "setVariables", "set": { "vault": { "$": "vars.secret" } } } ]""");

        Assert.Contains(Findings(laundered), finding => finding.Code == ValidationCodes.WF013);
        Assert.DoesNotContain(Findings(kept), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void What_a_branch_hands_back_keeps_its_secrecy()
    {
        var document = Document(
            $$"""
            { "code": "SPLIT", "kind": "fork", "name": { "en": "Split", "ar": "تفريع" },
              "branches": [ { "code": "A", "start": "A_END", "outputs": ["secret", "note"] } ], "join": "all" },
            { "code": "A_END", "kind": "end", "name": { "en": "End of A", "ar": "نهاية" }, "outcome": "DONE" },
            {{Send("branches.A.secret")}}
            """,
            $$"""
            { "code": "BEGIN", "from": "START", "to": "SPLIT", "trigger": "automatic", "order": 1 },
            { "code": "JOINED", "from": "SPLIT", "to": "SEND", "trigger": "joined", "order": 1 },
            {{Sent}}
            """);

        Assert.Contains(Findings(document), finding => finding.Code == ValidationCodes.WF013);
        Assert.DoesNotContain(Findings(document.Replace("branches.A.secret", "branches.A.note", StringComparison.Ordinal)), finding => finding.Code == ValidationCodes.WF013);
    }

    [Fact]
    public void A_value_keeps_its_secrecy_across_a_call()
    {
        static string Calling(string input, string read) => Document(
            $$"""
            { "code": "CALL", "kind": "call", "name": { "en": "Call", "ar": "نداء" },
              "call": { "definition": "buying.other", "input": { "{{input}}": { "$": "vars.secret" } }, "outputs": ["hidden", "shown"] } },
            {{Send(read)}}
            """,
            $$"""
            { "code": "BEGIN", "from": "START", "to": "CALL", "trigger": "automatic", "order": 1 },
            { "code": "JOINED", "from": "CALL", "to": "SEND", "trigger": "joined", "order": 1 },
            {{Sent}}
            """);
        var catalog = ValidationCatalog.Empty with
        {
            PublishedDefinitionKeys = ["buying.other"],
            SensitiveVariables = [new("buying.other", "hidden"), new("buying.other", "kept")],
        };

        // Handed over as a variable the called definition keeps sensitive, and only what it shows is read back.
        Assert.DoesNotContain(Findings(Calling("kept", "calls.CALL.shown"), catalog), finding => finding.Code == ValidationCodes.WF013);
        // Handed over as a plain variable of the called definition.
        Assert.Contains(Findings(Calling("plain", "calls.CALL.shown"), catalog), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("call", StringComparison.Ordinal));
        // What the called definition keeps sensitive is read back into the input of a job.
        Assert.Contains(Findings(Calling("kept", "calls.CALL.hidden"), catalog), finding => finding.Code == ValidationCodes.WF013 && finding.Path.Contains("job", StringComparison.Ordinal));
    }

    [Fact]
    public void The_engine_refuses_to_put_a_sensitive_variable_in_the_input_of_a_job()
    {
        var started = Begin(JobOf("vars.secret"));

        var refusal = Assert.Single(started.Errors);
        Assert.Equal(WorkflowErrors.Action.DataError.Code, refusal.Code);
        Assert.Contains("The sensitive variable 'secret' never leaves the service.", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_engine_masks_a_sensitive_variable_in_a_title()
    {
        var started = Begin(TaskTitled("Check {vars.secret} of {vars.note}"));

        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        Assert.Equal("Check *** of plain", Assert.Single(started.Value.Tasks).TitleEn);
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
