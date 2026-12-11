using System.Collections.Frozen;
using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// A rule that is `scoped` matches a membership at the scope of the case or at `*` only, on every path that reads
/// it; and a rule may ask for the manager of a person the data of the case names (docs/WORKFLOW-PLAN.md §3.0, §3.3).
/// </summary>
public sealed class ScopedMembershipTests
{
    private const string Clerks = "\"actors\": { \"groups\": [\"CLERKS\"] }";
    private const string Named =
        "\"actors\": { \"users\": [\"a1111111-1111-1111-1111-111111111111\", \"a2222222-2222-2222-2222-222222222222\", \"a3333333-3333-3333-3333-333333333333\"] },";

    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Requester = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = Guid.Parse("e1111111-1111-1111-1111-111111111111");
    private static readonly Guid Boss = Guid.Parse("b1111111-1111-1111-1111-111111111111");
    private static readonly Actor North = Member(Guid.Parse("a1111111-1111-1111-1111-111111111111"), "NORTH");
    private static readonly Actor South = Member(Guid.Parse("a2222222-2222-2222-2222-222222222222"), "SOUTH");
    private static readonly Actor Everywhere = Member(Guid.Parse("a3333333-3333-3333-3333-333333333333"), "*");

    private static Actor Member(Guid id, string scope, string group = "buying:CLERKS") =>
        Actor.Of(id, [(group, scope)], FrozenSet<string>.Empty);

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static string Changed(string document, string old, string @new)
    {
        Assert.Contains(old, document, StringComparison.Ordinal);
        return document.Replace(old, @new, StringComparison.Ordinal);
    }

    private static EngineContext At(CompiledDefinition definition) => new()
    {
        Definition = definition,
        DefinitionId = Guid.Parse("d0000000-0000-0000-0000-000000000002"),
        DefinitionVersion = 1,
        Now = Now,
    };

    private static CaseWork Start(EngineContext context, string scope, string? variables = null)
    {
        var data = variables is null ? OrderedMap<DataValue>.Empty : DataValue.Parse(variables).AsMap()!;
        var started = CaseEngine.Start(context, new StartRequest(null, scope, data, Actor.Of(Requester)));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    [Fact]
    public void a_scoped_rule_takes_a_membership_at_the_scope_of_the_case_or_everywhere()
    {
        var scoped = Compile(Changed(SampleDocuments.Settlement, Clerks, "\"actors\": { \"groups\": [\"CLERKS\"], \"scoped\": true }"));
        var work = Start(At(scoped), "NORTH");
        var task = Assert.Single(work.Tasks);
        var candidate = Assert.Single(task.Candidates);
        Assert.Equal((CandidateKind.Group, "buying:CLERKS", "NORTH"), (candidate.Kind, candidate.Value, candidate.Scope));

        // A clerk of another unit is no candidate of this case; a clerk of this unit, or of every unit, is.
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Claim(At(scoped), work, task.Id, South).Errors));
        Assert.True(CaseEngine.Claim(At(scoped), work, task.Id, North).IsSuccess);
        Assert.True(CaseEngine.Release(At(scoped), work, task.Id, North).IsSuccess);
        Assert.True(CaseEngine.Claim(At(scoped), work, task.Id, Everywhere).IsSuccess);
    }

    [Fact]
    public void a_rule_that_is_not_scoped_takes_any_membership()
    {
        var open = Compile(SampleDocuments.Settlement);
        var work = Start(At(open), "NORTH");
        var task = Assert.Single(work.Tasks);
        Assert.Equal(TaskCandidate.AnyScope, Assert.Single(task.Candidates).Scope);
        Assert.True(CaseEngine.Claim(At(open), work, task.Id, South).IsSuccess);
    }

    [Fact]
    public void the_people_a_scoped_group_names_are_its_members_at_the_scope_of_the_case()
    {
        var board = Compile(Changed(SampleDocuments.Committee, Named, "\"actors\": { \"groups\": [\"BOARD\"], \"scoped\": true },"));
        var context = new EngineContext
        {
            Definition = board,
            DefinitionId = Guid.Parse("d0000000-0000-0000-0000-000000000003"),
            DefinitionVersion = 1,
            Now = Now,
            Members = new Dictionary<string, IReadOnlyList<Guid>> { ["buying:BOARD"] = [North.Id, South.Id, Everywhere.Id] },
            MembersAt = new Dictionary<string, IReadOnlyList<Guid>>
            {
                ["buying:BOARD|NORTH"] = [North.Id],
                ["buying:BOARD|SOUTH"] = [South.Id],
                ["buying:BOARD|*"] = [Everywhere.Id],
            },
        };

        // The ballots of a case of the north go to the member of the north and to the member of every unit.
        var work = Start(context, "NORTH");
        Assert.Equal([North.Id, Everywhere.Id], work.Tasks.Where(task => task.IsOpen).Select(task => task.Assignee!.Value).Order());
    }

    [Fact]
    public void a_manager_of_a_person_the_data_names_is_asked_for_and_found_once_the_links_are_there()
    {
        var leave = Compile(SampleDocuments.Leave);
        Assert.Single(leave.ManagerRules);
        var context = new EngineContext
        {
            Definition = leave,
            DefinitionId = Guid.Parse("d0000000-0000-0000-0000-000000000004"),
            DefinitionVersion = 1,
            Now = Now,
            ManagersOf = new HashSet<Guid> { Requester },
        };
        var work = Start(context, "*");
        var fill = Assert.Single(work.Tasks);
        Assert.Empty(context.ManagersMissing);

        // The form names the employee: the next step asks for their manager, whose links nobody loaded.
        var inputs = DataValue.Parse("{\"employee\":\"" + Employee.ToString("D") + "\"}").AsMap()!;
        Assert.True(CaseEngine.Complete(context, work, fill.Id, Actor.Of(Requester), new ManualAction("SEND", inputs)).IsSuccess);
        Assert.Equal([Employee], context.ManagersMissing);

        // With the links, the same command on the case as it was gives the task to the manager.
        var again = Start(context, "*");
        context.AddManagers([Employee], [new ManagerLink(Employee, "buying", "line", Boss)]);
        Assert.Empty(context.ManagersMissing);
        Assert.True(CaseEngine.Complete(context, again, Assert.Single(again.Tasks).Id, Actor.Of(Requester), new ManualAction("SEND", inputs)).IsSuccess);
        var ask = again.Tasks.Single(task => task.IsOpen);
        var manager = Assert.Single(ask.Candidates);
        Assert.Equal((CandidateKind.User, Boss.ToString("D")), (manager.Kind, manager.Value));

        // Read later by a context that lacks them, the case says whose links it needs.
        var later = new EngineContext
        {
            Definition = leave,
            DefinitionId = context.DefinitionId,
            DefinitionVersion = 1,
            Now = Now,
            ManagersOf = new HashSet<Guid> { Requester },
        };
        CaseEngine.AskManagers(later, again);
        Assert.Equal([Employee], later.ManagersMissing);
    }
}
