namespace Workflow.Domain.Tests.Definitions;

/// <summary>Small documents the tests share.</summary>
internal static class Documents
{
    /// <summary>The smallest document the parser accepts: a start, an end and one automatic transition.</summary>
    public const string Minimal = """
        {
          "schemaVersion": 1,
          "key": "buying.minimal",
          "owner": "buying",
          "name": { "en": "Minimal", "ar": "الأدنى" },
          "steps": [
            { "code": "START", "name": { "en": "Start", "ar": "البداية" }, "kind": "start" },
            { "code": "DONE", "name": { "en": "Done", "ar": "النهاية" }, "kind": "end", "outcome": "DONE" }
          ],
          "transitions": [
            { "code": "BEGIN", "from": "START", "to": "DONE", "trigger": "automatic", "order": 1 }
          ]
        }
        """;
}
