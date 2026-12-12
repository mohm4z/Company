using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Definitions.Validation;

namespace Workflow.Domain.Definitions;

/// <summary>
/// Reads a definition document (docs/plans/WORKFLOW-PLAN.md §§3.1–3.4) from JSON text. It judges the shape of the text and
/// the grammar of each value — never how values relate to each other, which is the validator's work (§3.5) — and it
/// never throws, whatever the text.
/// <code>
/// var result = DefinitionParser.Parse(json);
/// if (result.IsSuccess) { use(result.Document); } else { show(result.Findings); }
/// </code>
/// A finding refuses the whole text: there is a document only when there is no finding. The parser applies no default:
/// a property that is not written is null in the model.
/// </summary>
public static class DefinitionParser
{
    /// <summary>The findings one reading lists at most; one more says that the reading stopped there.</summary>
    public const int MaxFindings = 100;

    /// <summary>The deepest nesting of JSON a text may have; deeper text is refused as malformed.</summary>
    public const int MaxDepth = JsonText.MaxDepth;

    public static DefinitionParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Malformed("The text is empty.");
        }

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(json, JsonText.ReadOptions);
        }
        catch (JsonException exception)
        {
            return Malformed(exception.LineNumber is { } line && exception.BytePositionInLine is { } position
                ? $"The text is not valid JSON (line {line + 1}, byte {position + 1})."
                : "The text is not valid JSON.");
        }
        catch (ArgumentException)
        {
            // Text that cannot be encoded: a surrogate without its pair.
            return Malformed("The text is not valid JSON.");
        }

        using (parsed)
        {
            var reader = new DefinitionReader();
            var document = reader.ReadDocument(parsed.RootElement);
            if (document is not null && !reader.HasFindings)
            {
                return DefinitionParseResult.Success(document);
            }

            var findings = new List<ValidationFinding>(reader.Findings);
            if (reader.IsFull)
            {
                findings.Add(Finding($"The reading stopped after {MaxFindings} findings; there may be more."));
            }
            else if (findings.Count == 0)
            {
                // Unreachable as long as every refusal is reported; a text is never accepted by silence.
                findings.Add(Finding("The text is not a definition document."));
            }

            return DefinitionParseResult.Failure(findings);
        }
    }

    private static DefinitionParseResult Malformed(string message) => DefinitionParseResult.Failure([Finding(message)]);

    private static ValidationFinding Finding(string message) => ValidationFinding.Error(ValidationCodes.WF001, DefinitionPath.Root, message);
}

/// <summary>
/// What <see cref="DefinitionParser.Parse"/> answers: the document, or the findings that refuse the text — never both
/// and never neither.
/// </summary>
public sealed record DefinitionParseResult
{
    private DefinitionParseResult(DefinitionDocument? document, ValueList<ValidationFinding> findings)
    {
        Document = document;
        Findings = findings;
    }

    /// <summary>The document; null when the text was refused.</summary>
    public DefinitionDocument? Document { get; }

    /// <summary>Why the text was refused, in the sequence the text was read; empty when there is a document. Every finding is an error.</summary>
    public ValueList<ValidationFinding> Findings { get; }

    [MemberNotNullWhen(true, nameof(Document))]
    public bool IsSuccess => Document is not null;

    /// <summary>The findings as a report, to be handled like the validator's.</summary>
    public ValidationReport Report => new(Findings);

    public static DefinitionParseResult Success(DefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new DefinitionParseResult(document, []);
    }

    /// <summary>A refusal; an <see cref="ArgumentException"/> when <paramref name="findings"/> is empty.</summary>
    public static DefinitionParseResult Failure(IEnumerable<ValidationFinding> findings)
    {
        var list = findings.ToValueList();
        return list.Count > 0
            ? new DefinitionParseResult(null, list)
            : throw new ArgumentException("A refusal needs at least one finding.", nameof(findings));
    }
}
