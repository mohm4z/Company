using Workflow.Domain.Cases;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;
using Workflow.TestSupport;

namespace Workflow.Domain.Tests.Engine;

/// <summary>
/// The people who vote at a multi-person step are fixed when the step is entered, and each of them — or the person
/// who votes in their place — has one vote (docs/WORKFLOW-PLAN.md, multi-person steps).
/// </summary>
public sealed class VotingElectorateTests
{
    private const string Named =
        "\"actors\": { \"users\": [\"a1111111-1111-1111-1111-111111111111\", \"a2222222-2222-2222-2222-222222222222\", \"a3333333-3333-3333-3333-333333333333\"] },";

    private static readonly DateTime Now = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid DefinitionId = Guid.NewGuid();
    private static readonly Actor Requester = Actor.Of(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly Actor First = Actor.Of(Guid.Parse("a1111111-1111-1111-1111-111111111111"), "buying:BOARD");
    private static readonly Actor Second = Actor.Of(Guid.Parse("a2222222-2222-2222-2222-222222222222"), "buying:BOARD", "buying:STANDBY");
    private static readonly Actor Third = Actor.Of(Guid.Parse("a3333333-3333-3333-3333-333333333333"), "buying:BOARD");
    private static readonly Actor Clerk = Actor.Of(Guid.Parse("c1111111-1111-1111-1111-111111111111"), "buying:STANDBY");
    private static readonly Actor Colleague = Actor.Of(Guid.Parse("c2222222-2222-2222-2222-222222222222"), "buying:STANDBY");
    private static readonly Actor Operator = Actor.Of(Guid.Parse("d1111111-1111-1111-1111-111111111111"));

    private static readonly Dictionary<string, IReadOnlyList<Guid>> Everyone = new()
    {
        ["buying:BOARD"] = [First.Id, Second.Id, Third.Id],
        ["buying:STANDBY"] = [Second.Id, Clerk.Id, Colleague.Id],
    };

    /// <summary>The committee is a group, not a list of names.</summary>
    private static readonly string Board = Changed(SampleDocuments.Committee, Named, "\"actors\": { \"groups\": [\"BOARD\"] },");

    /// <summary>A ballot nobody cast by its due time is offered to the standby group, one of whom is a voter too.</summary>
    private static readonly string Late = Changed(SampleDocuments.Committee, Named,
        Named + " \"sla\": \"P1D\", \"escalation\": [ { \"after\": \"PT0S\", \"action\": \"reassign\", \"to\": { \"groups\": [\"STANDBY\"] } } ],");

    private static string Changed(string document, string old, string @new)
    {
        Assert.Contains(old, document, StringComparison.Ordinal);
        return document.Replace(old, @new, StringComparison.Ordinal);
    }

    private static CompiledDefinition Compile(string json)
    {
        var parsed = DefinitionParser.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Findings));
        var report = DefinitionValidator.Validate(parsed.Document!, ValidationCatalog.Empty);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));
        return new CompiledDefinition(parsed.Document!);
    }

    private static EngineContext At(CompiledDefinition definition, IReadOnlyDictionary<string, IReadOnlyList<Guid>>? members = null, TimeSpan later = default) => new()
    {
        Definition = definition,
        DefinitionId = DefinitionId,
        DefinitionVersion = 1,
        Now = Now + later,
        Members = members ?? Everyone,
    };

    private static CaseWork Start(CompiledDefinition definition, IReadOnlyDictionary<string, IReadOnlyList<Guid>>? members = null)
    {
        var started = CaseEngine.Start(At(definition, members), new StartRequest(null, "*", OrderedMap<DataValue>.Empty, Requester));
        Assert.True(started.IsSuccess, string.Join("; ", started.Errors));
        return started.Value;
    }

    private static ManualAction Say(string action) => new(action, OrderedMap<DataValue>.Empty);

    [Fact]
    public void the_members_of_a_group_vote_one_by_one()
    {
        var board = Compile(Board);
        Assert.Contains("buying:BOARD", board.RecipientGroups);
        var work = Start(board);

        // Each member holds a ballot of their own: no shared task one of them could settle alone.
        Assert.Equal([First.Id, Second.Id, Third.Id], work.Tasks.Where(task => task.IsOpen).Select(task => task.Assignee!.Value));
        Assert.All(work.Tasks, task => Assert.Equal(CandidateKind.User, Assert.Single(task.Candidates).Kind));

        // An approval needs all three: one member does not decide.
        var mine = work.Tasks.Single(task => task.Assignee == First.Id);
        Assert.True(CaseEngine.Complete(At(board), work, mine.Id, First, Say("APPROVE")).IsSuccess);
        Assert.Equal(("VOTE", CaseStatus.Running), (work.Case.Step, work.Case.Status));

        // A member who joins the group later has no ballot of this visit.
        Assert.Equal(2, work.Tasks.Count(task => task.IsOpen));
    }

    [Fact]
    public void a_committee_with_nobody_in_it_waits_for_a_repair_and_nobody_decides_alone()
    {
        var board = Compile(Board);
        var nobody = new Dictionary<string, IReadOnlyList<Guid>>();
        var work = Start(board, nobody);

        Assert.Empty(work.Tasks);
        var incident = Assert.Single(work.Incidents);
        Assert.Equal((IncidentKind.NobodyResolved, null, true), (incident.Kind, incident.RefId, incident.IsOpen));
        Assert.Equal(("VOTE", CaseStatus.Running), (work.Case.Step, work.Case.Status));

        // Still nobody: the incident stays.
        Assert.Equal(WorkflowErrors.Incident.StillFailing, Assert.Single(CaseEngine.ResolveIncident(At(board, nobody), work, incident.Id, Operator).Errors));

        // The group has its people now: each gets a ballot.
        Assert.True(CaseEngine.ResolveIncident(At(board), work, incident.Id, Operator).IsSuccess);
        Assert.Equal((IncidentStatus.Resolved, "Repaired"), (incident.Status, incident.Resolution));
        Assert.Equal(3, work.Tasks.Count(task => task.IsOpen && task.Assignee is not null));
    }

    [Fact]
    public void the_fallback_of_a_committee_votes_under_the_same_rule()
    {
        var board = Compile(Changed(Board, "\"multi\":", "\"fallback\": { \"groups\": [\"STANDBY\"] }, \"multi\":"));
        var work = Start(board, new Dictionary<string, IReadOnlyList<Guid>> { ["buying:STANDBY"] = [Clerk.Id, Colleague.Id] });

        Assert.Equal([Clerk.Id, Colleague.Id], work.Tasks.Select(task => task.Assignee!.Value));

        // Two voters, and a rejection needs two: the first rejection does not close the step.
        Assert.True(CaseEngine.Complete(At(board), work, work.Tasks[0].Id, Clerk, Say("REJECT")).IsSuccess);
        Assert.Equal(CaseStatus.Running, work.Case.Status);
        Assert.True(CaseEngine.Complete(At(board), work, work.Tasks[1].Id, Colleague, Say("REJECT")).IsSuccess);
        Assert.Equal((CaseStatus.Completed, "REJECTED"), (work.Case.Status, work.Case.Outcome));
    }

    [Fact]
    public void a_ballot_offered_again_reaches_only_people_without_a_vote_and_each_votes_once()
    {
        var late = Compile(Late);
        var work = Start(late);
        var due = TimeSpan.FromDays(1);
        WorkTask BallotOf(Actor voter) => work.Tasks.Single(task => task.Candidates.Any(candidate => candidate.Value == voter.Id.ToString("D")));
        var (first, second) = (BallotOf(First), BallotOf(Second));
        void Escalate(WorkTask ballot)
        {
            var timer = work.Timers.Single(timer => timer.Kind == TimerKind.Escalation && timer.TaskId == ballot.Id);
            Assert.True(CaseEngine.FireTimer(At(late, later: due), work, timer.Id).IsSuccess);
        }

        // Third voted in time. The ballots of First and Second are late and go to the standby people.
        Assert.True(CaseEngine.Complete(At(late), work, BallotOf(Third).Id, Third, Say("APPROVE")).IsSuccess);
        Escalate(first);
        Escalate(second);

        // The group is named person by person, and Second, a voter, is not among them.
        string[] standby = [Clerk.Id.ToString("D"), Colleague.Id.ToString("D")];
        Assert.All(new[] { first, second }, ballot =>
        {
            Assert.Equal((WorkTaskStatus.Ready, null), (ballot.Status, ballot.Assignee));
            Assert.All(ballot.Candidates, candidate => Assert.Equal(CandidateKind.User, candidate.Kind));
            Assert.Equal(standby, ballot.Candidates.Select(candidate => candidate.Value).Order());
        });
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Claim(At(late, later: due), work, first.Id, Second).Errors));

        // The clerk takes one ballot, and no second one, by claim or without.
        Assert.True(CaseEngine.Claim(At(late, later: due), work, first.Id, Clerk).IsSuccess);
        Assert.Equal(WorkflowErrors.Task.OneVoteEach, Assert.Single(CaseEngine.Claim(At(late, later: due), work, second.Id, Clerk).Errors));
        Assert.True(CaseEngine.Complete(At(late, later: due), work, first.Id, Clerk, Say("REJECT")).IsSuccess);
        Assert.Equal(WorkflowErrors.Task.OneVoteEach, Assert.Single(CaseEngine.Complete(At(late, later: due), work, second.Id, Clerk, Say("REJECT")).Errors));
        Assert.Equal(("VOTE", CaseStatus.Running), (work.Case.Step, work.Case.Status));

        // A person who voted is handed no other ballot either.
        Assert.True(CaseEngine.Claim(At(late, later: due), work, second.Id, Colleague).IsSuccess);
        Assert.Equal(WorkflowErrors.Task.NotCandidate, Assert.Single(CaseEngine.Delegate(At(late, later: due), work, second.Id, Colleague, Clerk.Id, null).Errors));

        // The colleague casts the second rejection: two different people rejected.
        Assert.True(CaseEngine.Complete(At(late, later: due), work, second.Id, Colleague, Say("REJECT")).IsSuccess);
        Assert.Equal((CaseStatus.Completed, "REJECTED"), (work.Case.Status, work.Case.Outcome));
    }
}
