using System.Reflection;
using Workflow.Contracts.Commands;

namespace Workflow.Application.Tests.Contracts;

/// <summary>
/// The factories of docs/plans/WORKFLOW-PLAN.md §6.3: one for each command and for each way of naming its case. A factory
/// sets the CommandId once, because the service applies a command once however often it is delivered, and the
/// CommandKey by the rule of the plan, so that a sender cannot give the commands of one case tree a second key.
/// </summary>
public class WorkflowCommandsTests
{
    private const string Client = "buying";
    private const string DefinitionKey = "buying.purchase-approval";
    private const string BusinessKey = "PR-2026-00417";

    /// <summary>The key of the case tree: the definition key, a bar and the business key.</summary>
    private const string TreeKey = "buying.purchase-approval|PR-2026-00417";

    /// <summary>
    /// The CommandKey an event carries when the root of its tree was started without a business key: the id of the root
    /// stands where the business key would. No factory could derive it; its caller reads it from the event.
    /// </summary>
    private const string KeyFromAnEvent = "buying.purchase-approval|5b0e7d52-9c1a-4f6e-8a3d-2f4c6e8a1b30";

    private const string ReviewerKey = "f1d3b5a7-c9e0-4a2c-8e6b-4d2f0a8c6e53";
    private const string ManagerKey = "8a2c4e6f-0b1d-4c3e-b5a7-9d1f3b5c7e41";

    private const string Message = "purchase-withdrawn";
    private const string Variables = """{"reference":"PR-2026-00417","amount":18500}""";
    private const string Payload = """{"reason":"no longer needed"}""";
    private const string Result = """{"recordNumber":"REC-88012"}""";

    private static readonly Guid CommandId = Guid.Parse("1f0e9d8c-7b6a-4a5b-9c4d-3e2f1a0b9c81");
    private static readonly Guid CaseId = Guid.Parse("5b0e7d52-9c1a-4f6e-8a3d-2f4c6e8a1b30");
    private static readonly Guid MessageId = Guid.Parse("a3c5e7f9-1b2d-4f4a-b6c8-0e2a4c6e8f75");
    private static readonly Guid JobId = Guid.Parse("7e1c3a5f-9b2d-4f6a-8c0e-4a6c8e0b2d4f");
    private static readonly Guid Requester = Guid.Parse("3c7e9a1b-5d2f-4b8c-9e6a-1f3d5b7c9e20");
    private static readonly Guid Reviewer = Guid.Parse(ReviewerKey);
    private static readonly Guid Manager = Guid.Parse(ManagerKey);
    private static readonly Guid Deputy = Guid.Parse("4b6d8f0a-2c1e-4e3a-9c7b-5e3a1c9f7b64");

    /// <summary>
    /// Every factory, called with the CommandId of its caller or without one, beside the key the plan gives its command:
    /// the key of the case tree for a command that names its case by definition key and business key, the CommandKey
    /// its caller read from an event for one that names a case or a job by id, the subject for the directory.
    /// </summary>
    private static readonly Dictionary<string, (Func<Guid?, object> Build, string CommandKey)> Factories = new()
    {
        ["StartCase"] = (
            id => WorkflowCommands.StartCase(Client, DefinitionKey, BusinessKey, Variables, commandId: id), TreeKey),
        ["DeliverMessage by key"] = (
            id => WorkflowCommands.DeliverMessage(Client, DefinitionKey, BusinessKey, MessageId, Message, Payload, commandId: id),
            TreeKey),
        ["DeliverMessage by id"] = (
            id => WorkflowCommands.DeliverMessage(Client, KeyFromAnEvent, CaseId, MessageId, Message, Payload, commandId: id),
            KeyFromAnEvent),
        ["CompleteJob"] = (id => WorkflowCommands.CompleteJob(Client, KeyFromAnEvent, JobId, 1, Result, id), KeyFromAnEvent),
        ["FailJob"] = (
            id => WorkflowCommands.FailJob(Client, KeyFromAnEvent, JobId, 1, "REGISTER_UNAVAILABLE", null, true, id),
            KeyFromAnEvent),
        ["CancelCase by key"] = (
            id => WorkflowCommands.CancelCase(Client, DefinitionKey, BusinessKey, "duplicate", commandId: id), TreeKey),
        ["CancelCase by id"] = (
            id => WorkflowCommands.CancelCase(Client, KeyFromAnEvent, CaseId, "duplicate", commandId: id), KeyFromAnEvent),
        ["UpdateCaseVariables by key"] = (
            id => WorkflowCommands.UpdateCaseVariables(Client, DefinitionKey, BusinessKey, Variables, commandId: id), TreeKey),
        ["UpdateCaseVariables by id"] = (
            id => WorkflowCommands.UpdateCaseVariables(Client, KeyFromAnEvent, CaseId, Variables, commandId: id), KeyFromAnEvent),
        ["UpsertPerson"] = (id => WorkflowCommands.UpsertPerson(Client, Reviewer, null, [], [], id), ReviewerKey),
        ["SetAvailability"] = (id => WorkflowCommands.SetAvailability("people", Manager, commandId: id), ManagerKey),
    };

    public static TheoryData<string> FactoryNames => [.. Factories.Keys];

    [Theory]
    [MemberData(nameof(FactoryNames))]
    public void A_factory_sets_the_command_key_by_the_rule_of_the_plan(string factory)
    {
        var (build, commandKey) = Factories[factory];

        Assert.Equal(commandKey, Read<string>(build(null), "CommandKey"));
    }

    [Theory]
    [MemberData(nameof(FactoryNames))]
    public void A_factory_makes_a_new_CommandId_for_each_command(string factory)
    {
        var build = Factories[factory].Build;

        var first = Read<Guid>(build(null), "CommandId");
        var second = Read<Guid>(build(null), "CommandId");

        Assert.NotEqual(Guid.Empty, first);
        Assert.NotEqual(Guid.Empty, second);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [MemberData(nameof(FactoryNames))]
    public void A_factory_keeps_the_CommandId_of_its_caller(string factory) =>
        Assert.Equal(CommandId, Read<Guid>(Factories[factory].Build(CommandId), "CommandId"));

    /// <summary>
    /// Every command has a factory, the three that name a case by id or by key have one for each way, and the table
    /// above calls all of them.
    /// </summary>
    [Fact]
    public void There_is_a_factory_for_every_command_and_every_way_of_naming_its_case()
    {
        var factories = typeof(WorkflowCommands).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

        var perCommand = factories.GroupBy(factory => factory.ReturnType.Name).ToDictionary(group => group.Key, group => group.Count());
        var expected = ContractCatalog.Commands.ToDictionary(
            command => command.Name,
            command => command.GetProperty("CaseId") is null ? 1 : 2);

        Assert.Equal(expected.OrderBy(pair => pair.Key, StringComparer.Ordinal), perCommand.OrderBy(pair => pair.Key, StringComparer.Ordinal));
        Assert.Equal(factories.Length, Factories.Count);
        Assert.All(factories, factory => Assert.Equal(factory.Name, factory.ReturnType.Name));
    }

    [Fact]
    public void StartCase_carries_what_its_caller_gave()
    {
        var command = WorkflowCommands.StartCase(Client, DefinitionKey, BusinessKey, Variables, Requester, "HQ", 3, CommandId);

        Assert.Equal(new StartCase(CommandId, Client, TreeKey, DefinitionKey, BusinessKey, "HQ", 3, Variables, Requester), command);
    }

    [Fact]
    public void StartCase_names_no_scope_no_version_and_no_person_unless_its_caller_does()
    {
        var command = WorkflowCommands.StartCase(Client, DefinitionKey, BusinessKey, Variables, commandId: CommandId);

        Assert.Equal(new StartCase(CommandId, Client, TreeKey, DefinitionKey, BusinessKey, null, null, Variables, null), command);
    }

    [Fact]
    public void DeliverMessage_names_its_case_by_definition_key_and_business_key()
    {
        var command = WorkflowCommands.DeliverMessage(
            Client, DefinitionKey, BusinessKey, MessageId, Message, Payload, Requester, "HQ", CommandId);

        Assert.Equal(
            new DeliverMessage(CommandId, Client, TreeKey, MessageId, Message, null, DefinitionKey, BusinessKey, "HQ", Payload, Requester),
            command);
    }

    [Fact]
    public void DeliverMessage_names_its_case_by_id()
    {
        var command = WorkflowCommands.DeliverMessage(Client, KeyFromAnEvent, CaseId, MessageId, Message, Payload, Requester, CommandId);

        Assert.Equal(
            new DeliverMessage(CommandId, Client, KeyFromAnEvent, MessageId, Message, CaseId, null, null, null, Payload, Requester),
            command);
    }

    [Fact]
    public void CompleteJob_repeats_the_job_and_the_attempt_it_was_given()
    {
        var command = WorkflowCommands.CompleteJob(Client, KeyFromAnEvent, JobId, 2, Result, CommandId);

        Assert.Equal(new CompleteJob(CommandId, Client, KeyFromAnEvent, JobId, 2, Result), command);
    }

    [Fact]
    public void FailJob_repeats_the_job_and_the_attempt_it_was_given()
    {
        var command = WorkflowCommands.FailJob(
            Client, KeyFromAnEvent, JobId, 2, "REGISTER_UNAVAILABLE", "the register did not answer", true, CommandId);

        Assert.Equal(
            new FailJob(CommandId, Client, KeyFromAnEvent, JobId, 2, "REGISTER_UNAVAILABLE", "the register did not answer", true),
            command);
    }

    [Fact]
    public void CancelCase_names_its_case_by_definition_key_and_business_key()
    {
        var command = WorkflowCommands.CancelCase(Client, DefinitionKey, BusinessKey, "duplicate", Requester, "HQ", CommandId);

        Assert.Equal(
            new CancelCase(CommandId, Client, TreeKey, null, DefinitionKey, BusinessKey, "HQ", "duplicate", Requester), command);
    }

    [Fact]
    public void CancelCase_names_its_case_by_id()
    {
        var command = WorkflowCommands.CancelCase(Client, KeyFromAnEvent, CaseId, "duplicate", Requester, CommandId);

        Assert.Equal(new CancelCase(CommandId, Client, KeyFromAnEvent, CaseId, null, null, null, "duplicate", Requester), command);
    }

    [Fact]
    public void UpdateCaseVariables_names_its_case_by_definition_key_and_business_key()
    {
        var command = WorkflowCommands.UpdateCaseVariables(Client, DefinitionKey, BusinessKey, Variables, Requester, "HQ", CommandId);

        Assert.Equal(
            new UpdateCaseVariables(CommandId, Client, TreeKey, null, DefinitionKey, BusinessKey, "HQ", Variables, Requester),
            command);
    }

    [Fact]
    public void UpdateCaseVariables_names_its_case_by_id()
    {
        var command = WorkflowCommands.UpdateCaseVariables(Client, KeyFromAnEvent, CaseId, Variables, Requester, CommandId);

        Assert.Equal(
            new UpdateCaseVariables(CommandId, Client, KeyFromAnEvent, CaseId, null, null, null, Variables, Requester), command);
    }

    [Fact]
    public void UpsertPerson_is_keyed_by_its_subject_and_carries_the_groups_and_the_managers()
    {
        PersonGroup[] groups = [new("FINANCE", "HQ"), new("REQUESTERS", "*")];
        PersonManager[] managers = [new("line", Manager)];

        var command = WorkflowCommands.UpsertPerson(Client, Reviewer, "First finance reviewer", groups, managers, CommandId);

        Assert.Equal(new UpsertPerson(CommandId, Client, ReviewerKey, Reviewer, "First finance reviewer", groups, managers), command);
    }

    [Fact]
    public void SetAvailability_is_keyed_by_its_subject_and_carries_the_absence_and_the_deputy()
    {
        var from = new DateTimeOffset(2026, 12, 19, 21, 0, 0, TimeSpan.Zero);
        var until = new DateTimeOffset(2026, 12, 26, 21, 0, 0, TimeSpan.Zero);

        var command = WorkflowCommands.SetAvailability("people", Manager, true, from, until, Deputy, CommandId);

        Assert.Equal(new SetAvailability(CommandId, "people", ManagerKey, Manager, true, from, until, Deputy), command);
    }

    [Fact]
    public void SetAvailability_says_nothing_its_caller_did_not_say()
    {
        var command = WorkflowCommands.SetAvailability("people", Manager, commandId: CommandId);

        Assert.Equal(new SetAvailability(CommandId, "people", ManagerKey, Manager, null, null, null, null), command);
    }

    private static T Read<T>(object command, string property) =>
        Assert.IsType<T>(command.GetType().GetProperty(property)?.GetValue(command));
}
