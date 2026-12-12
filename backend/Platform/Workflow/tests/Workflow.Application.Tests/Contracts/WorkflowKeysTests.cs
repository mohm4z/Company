using System.Globalization;
using System.Text.RegularExpressions;
using Workflow.Contracts;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// The Kafka keys of docs/plans/WORKFLOW-PLAN.md §6.2 and §6.3. One string for a whole case tree is the only sequence Kafka
/// gives, so the sender of a command and the service that publishes the events must reach the same string from the
/// same values, and the string must fit the key column of the platform's outbox.
/// </summary>
public partial class WorkflowKeysTests
{
    private const string DefinitionKey = "buying.purchase-approval";

    /// <summary>The longest business key the engine keeps (§4, CASES.BUSINESS_KEY) and a Kafka command may carry (§6.3).</summary>
    private const int LongestBusinessKey = 128;

    private static readonly Guid RootCaseId = Guid.Parse("5B0E7D52-9C1A-4F6E-8A3D-2F4C6E8A1B30");

    [Fact]
    public void A_case_key_is_the_definition_key_a_bar_and_the_business_key() =>
        Assert.Equal("buying.purchase-approval|PR-2026-00417", WorkflowKeys.Case(DefinitionKey, "PR-2026-00417"));

    /// <summary>The function joins and does nothing else: the business key stays as its owner wrote it.</summary>
    [Fact]
    public void A_case_key_keeps_the_business_key_as_it_is_written() =>
        Assert.Equal("people.leave-request| LR 2026/93-a ", WorkflowKeys.Case("people.leave-request", " LR 2026/93-a "));

    [Fact]
    public void A_root_without_a_business_key_is_keyed_by_its_own_id_in_D_format()
    {
        var key = WorkflowKeys.Case(DefinitionKey, RootCaseId);

        Assert.Equal("buying.purchase-approval|5b0e7d52-9c1a-4f6e-8a3d-2f4c6e8a1b30", key);
        Assert.Equal(WorkflowKeys.Case(DefinitionKey, RootCaseId.ToString("D")), key);
    }

    [Fact]
    public void An_event_key_is_the_root_case_id_in_D_format() =>
        Assert.Equal("5b0e7d52-9c1a-4f6e-8a3d-2f4c6e8a1b30", WorkflowKeys.Event(RootCaseId));

    [Fact]
    public void A_directory_key_is_the_subject_as_lower_case_D_text() =>
        Assert.Equal(
            "f1d3b5a7-c9e0-4a2c-8e6b-4d2f0a8c6e53",
            WorkflowKeys.Person(Guid.Parse("F1D3B5A7-C9E0-4A2C-8E6B-4D2F0A8C6E53")));

    /// <summary>
    /// The length argument of §6.3. A definition key is <c>&lt;owner&gt;.&lt;name&gt;</c> of at most 30 characters each
    /// (§3.1) and a business key has at most 128, so the longest key is 61 + 1 + 128 = 190 characters, and the outbox
    /// keeps 200.
    /// </summary>
    [Fact]
    public void The_longest_legal_key_fits_the_outbox_key()
    {
        var owner = new string('a', 30);
        var name = new string('b', 30);
        var definitionKey = $"{owner}.{name}";
        var businessKey = new string('k', LongestBusinessKey);

        Assert.Matches(DefinitionKeyGrammar(), definitionKey);
        Assert.DoesNotMatch(DefinitionKeyGrammar(), $"{owner}a.{name}");
        Assert.DoesNotMatch(DefinitionKeyGrammar(), $"{owner}.{name}b");

        var longest = WorkflowKeys.Case(definitionKey, businessKey);

        Assert.Equal(190, longest.Length);
        Assert.True(longest.Length <= OutboxKeyLength(), $"A key of {longest.Length} characters does not fit the outbox.");
        Assert.True(WorkflowKeys.Case(definitionKey, RootCaseId).Length < longest.Length);
        Assert.True(WorkflowKeys.Event(RootCaseId).Length < longest.Length);
        Assert.True(WorkflowKeys.Person(RootCaseId).Length < longest.Length);
    }

    /// <summary>The length of OUTBOX_MESSAGES.MESSAGE_KEY, read where the platform's outbox maps it.</summary>
    private static int OutboxKeyLength()
    {
        var mapping = File.ReadAllText(Path.Combine(
            ContractCatalog.BackendRoot, "BuildingBlocks", "BB.Messaging", "Outbox", "OutboxMessageConfiguration.cs"));
        var length = OutboxKeyColumn().Match(mapping);

        Assert.True(length.Success, "The outbox no longer maps MESSAGE_KEY with a maximum length.");
        return int.Parse(length.Groups["length"].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The grammar of a definition key (§3.1).</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9-]{1,29}\.[a-z][a-z0-9-]{1,29}$")]
    private static partial Regex DefinitionKeyGrammar();

    [GeneratedRegex(@"HasColumnName\(""MESSAGE_KEY""\)\.HasMaxLength\((?<length>\d+)\)")]
    private static partial Regex OutboxKeyColumn();
}
