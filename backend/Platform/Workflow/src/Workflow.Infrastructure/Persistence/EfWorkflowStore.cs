using System.Collections.Frozen;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Directory;
using Workflow.Domain.Engine;

namespace Workflow.Infrastructure.Persistence;

/// <summary>The store over the service's own schema. The scoped context is the unit of work.</summary>
internal sealed class EfWorkflowStore(WorkflowDbContext db) : IWorkflowStore
{
    /// <summary>How many rows one statement of the retention round deletes by their ids (an Oracle list holds 1000).</summary>
    private const int TrimPart = 500;

    public void Add(Definition definition) => db.Definitions.Add(definition);

    public Task<Definition?> FindDefinitionAsync(Guid id, CancellationToken cancellationToken) =>
        db.Definitions.FirstOrDefaultAsync(definition => definition.Id == id, cancellationToken);

    public Task<Definition?> FindLiveDefinitionAsync(string key, string scope, CancellationToken cancellationToken)
    {
        var slot = key + "|" + scope;
        return db.Definitions.FirstOrDefaultAsync(definition => definition.LiveSlot == slot, cancellationToken);
    }

    public Task<Definition?> FindDefinitionVersionAsync(string key, string scope, int version, CancellationToken cancellationToken) =>
        db.Definitions.FirstOrDefaultAsync(definition => definition.Key == key && definition.Scope == scope && definition.Version == version, cancellationToken);

    public Task<Definition?> FindNewestDefinitionAsync(string key, string scope, CancellationToken cancellationToken) =>
        db.Definitions.Where(definition => definition.Key == key && definition.Scope == scope)
            .OrderByDescending(definition => definition.Version)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<string?> OwnerOfKeyAsync(string key, CancellationToken cancellationToken) =>
        db.Definitions.Where(definition => definition.Key == key).Select(definition => definition.Owner).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Definition>> ListDefinitionsAsync(CancellationToken cancellationToken) =>
        await db.Definitions.AsNoTracking()
            .OrderBy(definition => definition.Key).ThenBy(definition => definition.Scope).ThenByDescending(definition => definition.Version)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> PublishedKeysAsync(CancellationToken cancellationToken) =>
        await db.Definitions.Where(definition => definition.Status == DefinitionStatus.Published)
            .Select(definition => definition.Key).Distinct().ToListAsync(cancellationToken);

    public Task<bool> HasUsableVersionAsync(string key, int version, CancellationToken cancellationToken) =>
        db.Definitions.AnyAsync(
            definition => definition.Key == key && definition.Version == version && definition.Status != DefinitionStatus.Draft, cancellationToken);

    public Task<CaseWork?> LoadCaseAsync(Guid caseId, CancellationToken cancellationToken) => TreeAsync(caseId, forChange: true, cancellationToken);

    public Task<CaseWork?> ReadCaseAsync(Guid caseId, CancellationToken cancellationToken) => TreeAsync(caseId, forChange: false, cancellationToken);

    /// <summary>
    /// A case with the open cases of its tree and their open work: one read for each kind of work of the whole tree,
    /// not one for each case of it. A tree that is only read is not tracked.
    /// </summary>
    private async Task<CaseWork?> TreeAsync(Guid caseId, bool forChange, CancellationToken cancellationToken)
    {
        var target = await Of(db.Cases).FirstOrDefaultAsync(candidate => candidate.Id == caseId, cancellationToken);
        if (target is null)
        {
            return null;
        }

        // The open cases of its tree come with it: a command on one of them may move its parent or stop its children.
        var rootId = target.RootCaseId;
        var others = await Of(db.Cases)
            .Where(candidate => candidate.RootCaseId == rootId && candidate.Id != caseId && (candidate.Status == CaseStatus.Running || candidate.Status == CaseStatus.Suspended))
            .ToListAsync(cancellationToken);
        var members = others.Append(target)
            .OrderBy(member => member.Depth).ThenBy(member => member.StartedAt).ThenBy(member => member.BranchCode, StringComparer.Ordinal)
            .ToList();

        var inTree = db.Cases.Where(candidate => candidate.RootCaseId == rootId
            && (candidate.Id == caseId || candidate.Status == CaseStatus.Running || candidate.Status == CaseStatus.Suspended));
        var tasks = (await Of(db.Tasks)
            .Where(task => inTree.Any(member => member.Id == task.CaseId)
                && (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved || task.Status == WorkTaskStatus.Suspended))
            .OrderBy(task => task.CreatedAt)
            .ToListAsync(cancellationToken)).ToLookup(task => task.CaseId);
        var jobs = (await Of(db.Jobs)
            .Where(job => inTree.Any(member => member.Id == job.CaseId)
                && (job.Status == WorkJobStatus.Ready || job.Status == WorkJobStatus.Waiting || job.Status == WorkJobStatus.Leased || job.Status == WorkJobStatus.Incident))
            .ToListAsync(cancellationToken)).ToLookup(job => job.CaseId);

        // A timer that was given up comes too: the incident about it can put it back.
        var timers = (await Of(db.Timers)
            .Where(timer => inTree.Any(member => member.Id == timer.CaseId)
                && (timer.Status == TimerStatus.Pending || timer.Status == TimerStatus.Held || timer.Status == TimerStatus.Failed))
            .ToListAsync(cancellationToken)).ToLookup(timer => timer.CaseId);
        var messages = (await Of(db.KeptMessages)
            .Where(message => message.CaseId != null && inTree.Any(member => member.Id == message.CaseId))
            .ToListAsync(cancellationToken)).ToLookup(message => message.CaseId);
        var incidents = (await Of(db.Incidents)
            .Where(incident => incident.Status == IncidentStatus.Open && inTree.Any(member => member.Id == incident.CaseId))
            .ToListAsync(cancellationToken)).ToLookup(incident => incident.CaseId);

        var works = new Dictionary<Guid, CaseWork>();
        foreach (var member in members)
        {
            var work = new CaseWork(member, tasks[member.Id].ToList(), jobs[member.Id].ToList(), timers[member.Id].ToList(), messages[member.Id].ToList());
            work.Adopt(incidents[member.Id].ToList());
            works[member.Id] = work;
        }

        foreach (var member in members)
        {
            if (member.ParentCaseId is { } parentId && works.TryGetValue(parentId, out var parent))
            {
                parent.Attach(works[member.Id]);
            }
        }

        return works[caseId];

        IQueryable<T> Of<T>(DbSet<T> set)
            where T : class => forChange ? set : set.AsNoTracking();
    }

    public Task<Guid?> FindOpenCaseIdAsync(string openSlot, CancellationToken cancellationToken) =>
        db.Cases.Where(@case => @case.OpenSlot == openSlot).Select(@case => (Guid?)@case.Id).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> CaseIdOfTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        db.Tasks.Where(task => task.Id == taskId).Select(task => (Guid?)task.CaseId).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> CaseIdOfJobAsync(Guid jobId, CancellationToken cancellationToken) =>
        db.Jobs.Where(job => job.Id == jobId).Select(job => (Guid?)job.CaseId).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> CaseIdOfIncidentAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents.Where(incident => incident.Id == incidentId).Select(incident => (Guid?)incident.CaseId).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListIncidentsAsync(Guid? caseId, bool openOnly, int take, CancellationToken cancellationToken) =>
        await db.Incidents.AsNoTracking()
            .Where(incident => (caseId == null || incident.CaseId == caseId) && (!openOnly || incident.Status == IncidentStatus.Open))
            .OrderByDescending(incident => incident.LastSeenAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkJob>> ActivateJobsAsync(string jobType, string worker, Func<DateTime> clock, TimeSpan lease, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var seen = clock();

        // A suspended tree gives out no new work: its job waits for the resume.
        var open = await db.Jobs.AsNoTracking()
            .Where(job => job.JobType == jobType && job.Parked == null
                && (job.Status == WorkJobStatus.Ready || (job.Status == WorkJobStatus.Leased && job.LeaseUntil < seen))
                && db.Cases.Any(held => held.Id == job.CaseId && held.Status == CaseStatus.Running))
            .OrderBy(job => job.CreatedAt)
            .Take(max)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);
        var taken = new List<WorkJob>(open.Count);
        foreach (var id in open)
        {
            // The eligibility is repeated on the row itself: of several workers that saw the job, one takes it. Each
            // lease counts from the moment it is written, so the last job of a long batch gets its full time.
            var token = Guid.NewGuid();
            var now = clock();
            var until = now + lease;
            var rows = await db.Jobs
                .Where(row => row.Id == id && row.Parked == null
                    && (row.Status == WorkJobStatus.Ready || (row.Status == WorkJobStatus.Leased && row.LeaseUntil < now))
                    && db.Cases.Any(held => held.Id == row.CaseId && held.Status == CaseStatus.Running))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(row => row.Status, WorkJobStatus.Leased)
                        .SetProperty(row => row.LeaseOwner, worker)
                        .SetProperty(row => row.LeaseToken, (Guid?)token)
                        .SetProperty(row => row.LeaseUntil, (DateTime?)until)
                        .SetProperty(row => row.Version, row => row.Version + 1),
                    cancellationToken);

            // Only the lease this request wrote is answered: a row another worker took since is that worker's.
            if (rows == 1
                && await db.Jobs.AsNoTracking().FirstOrDefaultAsync(
                    row => row.Id == id && row.Status == WorkJobStatus.Leased && row.LeaseToken == token, cancellationToken) is { } job)
            {
                taken.Add(job);
            }
        }

        return taken;
    }

    public async Task<bool> ExtendJobAsync(Guid jobId, Guid leaseToken, DateTime now, DateTime until, CancellationToken cancellationToken) =>
        await db.Jobs
            .Where(row => row.Id == jobId && row.Status == WorkJobStatus.Leased && row.LeaseToken == leaseToken && row.LeaseUntil >= now)
            .ExecuteUpdateAsync(
                set => set.SetProperty(row => row.LeaseUntil, (DateTime?)until).SetProperty(row => row.Version, row => row.Version + 1),
                cancellationToken) == 1;

    public void Track(CaseWork work, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(work);
        foreach (var member in work.Root.Tree())
        {
            if (member.IsNew || (isNew && ReferenceEquals(member, work)))
            {
                db.Cases.Add(member.Case);
            }

            db.Tasks.AddRange(member.NewTasks);
            db.Jobs.AddRange(member.NewJobs);
            db.History.AddRange(member.History);
            db.Incidents.AddRange(member.NewIncidents);

            // A timer armed and cancelled by the same command never existed for anyone else.
            db.Timers.AddRange(member.NewTimers.Where(timer => timer.Status != TimerStatus.Cancelled));
            db.KeptMessages.AddRange(member.NewMessages);
            db.KeptMessages.RemoveRange(member.RemovedMessages);
        }
    }

    public async Task<IReadOnlyList<KeptMessage>> KeptForKeyAsync(string definitionKey, string scope, string businessKey, CancellationToken cancellationToken) =>
        await db.KeptMessages
            .Where(message => message.CaseId == null && message.DefinitionKey == definitionKey && message.Scope == scope && message.BusinessKey == businessKey)
            .OrderBy(message => message.ReceivedAt)
            .ToListAsync(cancellationToken);

    public void Add(KeptMessage message) => db.KeptMessages.Add(message);

    public void Add(AppliedRequest request) => db.AppliedRequests.Add(request);

    public void Keep(AppliedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (db.AppliedRequests.Local.All(known => known.RequestKey != request.RequestKey))
        {
            db.AppliedRequests.Add(request);
        }
    }

    public Task<AppliedRequest?> FindAppliedAsync(string requestKey, CancellationToken cancellationToken) =>
        db.AppliedRequests.AsNoTracking().FirstOrDefaultAsync(request => request.RequestKey == requestKey, cancellationToken);

    public Task<bool> WasAppliedAsync(string requestKey, CancellationToken cancellationToken) =>
        db.AppliedRequests.AnyAsync(request => request.RequestKey == requestKey, cancellationToken);

    public async Task<IReadOnlyList<(Guid TimerId, Guid CaseId)>> ClaimDueTimersAsync(string owner, DateTime now, DateTime until, int batch, CancellationToken cancellationToken)
    {
        var due = await db.Timers.AsNoTracking()
            .Where(timer => timer.Status == TimerStatus.Pending && timer.DueAt <= now && (timer.LeaseUntil == null || timer.LeaseUntil < now))
            .OrderBy(timer => timer.DueAt)
            .Take(batch)
            .Select(timer => new { timer.Id, timer.CaseId })
            .ToListAsync(cancellationToken);
        var claimed = new List<(Guid, Guid)>(due.Count);
        foreach (var timer in due)
        {
            // The eligibility is repeated on the row itself: a pod that read the same row a moment later takes none.
            var rows = await db.Timers
                .Where(row => row.Id == timer.Id && row.Status == TimerStatus.Pending && (row.LeaseUntil == null || row.LeaseUntil < now))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(row => row.LeaseOwner, owner)
                        .SetProperty(row => row.LeaseUntil, (DateTime?)until)
                        .SetProperty(row => row.Version, row => row.Version + 1),
                    cancellationToken);
            if (rows == 1)
            {
                claimed.Add((timer.Id, timer.CaseId));
            }
        }

        return claimed;
    }

    public Task ReleaseTimerAsync(Guid timerId, string owner, CancellationToken cancellationToken) =>
        db.Timers
            .Where(row => row.Id == timerId && row.LeaseOwner == owner && row.Status == TimerStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.LeaseOwner, (string?)null)
                    .SetProperty(row => row.LeaseUntil, (DateTime?)null)
                    .SetProperty(row => row.Version, row => row.Version + 1),
                cancellationToken);

    public async Task<TimerPostponement> PostponeTimerAsync(Guid timerId, string owner, DateTime now, TimeSpan backoff, TimeSpan maxBackoff, int maxAttempts, string error, CancellationToken cancellationToken)
    {
        var timer = await db.Timers.FirstOrDefaultAsync(row => row.Id == timerId && row.Status == TimerStatus.Pending && row.LeaseOwner == owner, cancellationToken);
        if (timer is null)
        {
            return TimerPostponement.NotHeld;
        }

        if (timer.IsLastAttempt(maxAttempts))
        {
            return TimerPostponement.LastAttempt;
        }

        timer.Postpone(now, backoff, maxBackoff, error);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return TimerPostponement.Postponed;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another round took the timer between the read and the write: it is theirs now.
            return TimerPostponement.NotHeld;
        }
    }

    public async Task<IReadOnlyList<(string DefinitionKey, string Scope, string BusinessKey)>> KeysWithKeptMessagesAsync(int take, CancellationToken cancellationToken)
    {
        var keys = await db.KeptMessages.AsNoTracking()
            .Where(message => message.CaseId == null && message.BusinessKey != null)
            .Select(message => new { message.DefinitionKey, message.Scope, message.BusinessKey })
            .Distinct()
            .Take(take)
            .ToListAsync(cancellationToken);
        return [.. keys.Select(key => (key.DefinitionKey, key.Scope, key.BusinessKey!))];
    }

    public async Task<IReadOnlyList<Guid>> TreesWithKeptMessagesAsync(DateTime now, int skip, int take, CancellationToken cancellationToken)
    {
        var trees = await db.KeptMessages.AsNoTracking()
            .Where(message => message.CaseId != null && message.ParkedFor == null && (message.ExpiresAt == null || message.ExpiresAt > now))
            .GroupBy(message => message.CaseId)
            .Select(group => new { CaseId = group.Key, Since = group.Min(message => message.ReceivedAt) })
            .OrderBy(tree => tree.Since)
            .ThenBy(tree => tree.CaseId)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);
        return [.. trees.Select(tree => tree.CaseId!.Value)];
    }

    public Task<int> DeleteExpiredMessagesAsync(DateTime now, CancellationToken cancellationToken) =>
        db.KeptMessages.Where(message => message.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkflowCase>> ListCasesAsync(Guid? startedBy, int take, CancellationToken cancellationToken) =>
        await db.Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == null && (startedBy == null || @case.StartedBy == startedBy))
            .OrderByDescending(@case => @case.StartedAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public Task<bool> CompletedInTreeAsync(Guid rootCaseId, Guid person, CancellationToken cancellationToken) =>
        db.Tasks.AsNoTracking().AnyAsync(
            task => task.CompletedBy == person && db.Cases.Any(member => member.Id == task.CaseId && member.RootCaseId == rootCaseId), cancellationToken);

    public async Task<IReadOnlyList<WorkflowCase>> ListReadableCasesAsync(
        Actor actor,
        IReadOnlyCollection<Guid> definitions,
        IReadOnlyCollection<(Guid Definition, string Scope)> scoped,
        IReadOnlyCollection<(Guid Definition, string Source, string Relation)> managed,
        int take,
        CancellationToken cancellationToken)
    {
        var id = actor.Id.ToString("D");
        var (groups, everywhere, memberships) = GroupsOf(actor);
        var permissions = actor.Permissions.ToList();
        var open = definitions.ToList();
        var person = actor.Id;
        var rows = await db.Cases.AsNoTracking()
            .Where(root => root.ParentCaseId == null
                && (root.StartedBy == person
                    || db.Cases.Any(member => member.RootCaseId == root.Id && member.StartedBy == person)
                    || open.Contains(root.DefinitionId)
                    || db.Tasks.Any(task =>
                        db.Cases.Any(member => member.Id == task.CaseId && member.RootCaseId == root.Id)
                        && (task.CompletedBy == person
                            // A task that is closed is nobody's to hold or to take: its candidates have no grant.
                            || ((task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved || task.Status == WorkTaskStatus.Suspended)
                                && (task.Assignee == person
                                    || task.Candidates.Any(candidate =>
                                        (candidate.Kind == CandidateKind.User && candidate.Value == id)
                                        || (candidate.Kind == CandidateKind.Group
                                            && ((candidate.Scope == TaskCandidate.AnyScope && groups.Contains(candidate.Value))
                                                || everywhere.Contains(candidate.Value)
                                                || memberships.Contains(candidate.Value + "|" + candidate.Scope)))
                                        || (candidate.Kind == CandidateKind.Permission && permissions.Contains(candidate.Value)))))))))
            .OrderByDescending(root => root.StartedAt)
            .Take(take)
            .ToListAsync(cancellationToken);
        if (scoped.Count == 0 && managed.Count == 0)
        {
            return rows;
        }

        // A rule that names the manager of the starter opens the cases the person's own people started.
        foreach (var by in managed.GroupBy(entry => (entry.Source, entry.Relation)))
        {
            var (source, relation) = by.Key;
            var ids = by.Select(entry => entry.Definition).Distinct().ToList();
            rows.AddRange(await db.Cases.AsNoTracking()
                .Where(root => root.ParentCaseId == null
                    && ids.Contains(root.DefinitionId)
                    && db.Managers.Any(link => link.Manager == person && link.Source == source && link.Relation == relation && link.Subject == root.StartedBy))
                .OrderByDescending(root => root.StartedAt)
                .Take(take)
                .ToListAsync(cancellationToken));
        }

        // A rule that is `scoped` opens a definition at the scopes of the person's memberships only.
        foreach (var at in scoped.GroupBy(pair => pair.Scope, StringComparer.Ordinal))
        {
            var scope = at.Key;
            var ids = at.Select(pair => pair.Definition).Distinct().ToList();
            rows.AddRange(await db.Cases.AsNoTracking()
                .Where(root => root.ParentCaseId == null && root.Scope == scope && ids.Contains(root.DefinitionId))
                .OrderByDescending(root => root.StartedAt)
                .Take(take)
                .ToListAsync(cancellationToken));
        }

        return [.. rows.DistinctBy(root => root.Id).OrderByDescending(root => root.StartedAt).Take(take)];
    }

    /// <summary>
    /// The groups of a person as a candidate row is matched against them: every group, the groups held at `*`, and
    /// each membership as `group|scope`. A row whose scope is `~` matches any membership; another one matches a
    /// membership at its scope or at `*`.
    /// </summary>
    private static (List<string> Groups, List<string> Everywhere, List<string> Memberships) GroupsOf(Actor actor)
    {
        const string wide = "|" + Definition.DefaultScope;
        return (
            [.. actor.Groups],
            [.. actor.Memberships.Where(membership => membership.EndsWith(wide, StringComparison.Ordinal)).Select(membership => membership[..^wide.Length])],
            [.. actor.Memberships]);
    }

    public async Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid caseId, long after, int take, CancellationToken cancellationToken) =>
        await db.History.AsNoTracking()
            .Where(line => line.CaseId == caseId && line.Seq > after)
            .OrderBy(line => line.Seq)
            .Take(take)
            .ToListAsync(cancellationToken);

    public Task<WorkTask?> FindTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        db.Tasks.AsNoTracking().FirstOrDefaultAsync(task => task.Id == taskId, cancellationToken);

    public async Task<IReadOnlyList<WorkTask>> ListTasksAsync(TaskView view, Actor actor, int take, CancellationToken cancellationToken)
    {
        var id = actor.Id.ToString("D");
        var (groups, everywhere, memberships) = GroupsOf(actor);
        var permissions = actor.Permissions.ToList();
        var tasks = view == TaskView.Mine
            ? db.Tasks.Where(task => task.Status == WorkTaskStatus.Reserved && task.Assignee == actor.Id)
            : db.Tasks.Where(task => task.Status == WorkTaskStatus.Ready && task.Candidates.Any(candidate =>
                (candidate.Kind == CandidateKind.User && candidate.Value == id)
                || (candidate.Kind == CandidateKind.Group
                    && ((candidate.Scope == TaskCandidate.AnyScope && groups.Contains(candidate.Value))
                        || everywhere.Contains(candidate.Value)
                        || memberships.Contains(candidate.Value + "|" + candidate.Scope)))
                || (candidate.Kind == CandidateKind.Permission && permissions.Contains(candidate.Value))));
        return await tasks.AsNoTracking()
            .OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public void Add(MigrationPlan plan) => db.MigrationPlans.Add(plan);

    public void Add(MigrationRefusal refusal) => db.MigrationRefusals.Add(refusal);

    public Task<MigrationPlan?> FindMigrationAsync(Guid id, CancellationToken cancellationToken) =>
        db.MigrationPlans.FirstOrDefaultAsync(plan => plan.Id == id, cancellationToken);

    public async Task<IReadOnlyList<MigrationPlan>> ListMigrationsAsync(int take, CancellationToken cancellationToken) =>
        await db.MigrationPlans.AsNoTracking().OrderByDescending(plan => plan.CreatedAt).Take(take).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<MigrationRefusal>> ListMigrationRefusalsAsync(Guid planId, int take, CancellationToken cancellationToken) =>
        await db.MigrationRefusals.AsNoTracking().Where(refusal => refusal.PlanId == planId).OrderBy(refusal => refusal.At).Take(take).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> RunningMigrationsAsync(CancellationToken cancellationToken) =>
        await db.MigrationPlans.AsNoTracking()
            .Where(plan => plan.Status == MigrationStatus.Running)
            .OrderBy(plan => plan.StartedAt)
            .Select(plan => plan.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> TreesToMoveAsync(Guid fromDefinitionId, Guid? planId, int take, CancellationToken cancellationToken) =>
        await db.Cases.AsNoTracking()
            .Where(@case => @case.DefinitionId == fromDefinitionId
                && (@case.Status == CaseStatus.Running || @case.Status == CaseStatus.Suspended)
                && (planId == null || !db.MigrationRefusals.Any(refusal => refusal.PlanId == planId && refusal.RootCaseId == @case.RootCaseId)))
            .Select(@case => @case.RootCaseId)
            .Distinct()
            .OrderBy(root => root)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, QueueLoad>> QueueLoadsAsync(string definitionKey, string queueCode, CancellationToken cancellationToken)
    {
        var rows = await db.Tasks.AsNoTracking()
            .Where(task => task.DefinitionKey == definitionKey && task.QueueCode == queueCode && task.Assignee != null)
            .GroupBy(task => task.Assignee)
            .Select(group => new
            {
                Person = group.Key,
                Held = group.Count(task => task.Status == WorkTaskStatus.Reserved),
                Last = group.Max(task => task.AssignedAt),
            })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Person!.Value, row => new QueueLoad(row.Held, row.Last));
    }

    public async Task<IReadOnlyList<(string DefinitionKey, string QueueCode)>> QueuesAwaitingAllocationAsync(CancellationToken cancellationToken) =>
        [.. (await db.Tasks.AsNoTracking()
            .Where(task => task.AwaitsAllocation && task.Status == WorkTaskStatus.Ready && task.QueueCode != null
                && db.Cases.Any(@case => @case.Id == task.CaseId && @case.Status == CaseStatus.Running))
            .Select(task => new { task.DefinitionKey, task.QueueCode })
            .Distinct()
            .OrderBy(queue => queue.DefinitionKey).ThenBy(queue => queue.QueueCode)
            .ToListAsync(cancellationToken)).Select(queue => (queue.DefinitionKey, queue.QueueCode!))];

    public async Task<IReadOnlyList<(Guid TaskId, Guid CaseId)>> TasksAwaitingAllocationAsync(
        string definitionKey, string queueCode, int skip, int take, CancellationToken cancellationToken) =>
        [.. (await db.Tasks.AsNoTracking()
            .Where(task => task.AwaitsAllocation && task.Status == WorkTaskStatus.Ready
                && task.DefinitionKey == definitionKey && task.QueueCode == queueCode
                && db.Cases.Any(@case => @case.Id == task.CaseId && @case.Status == CaseStatus.Running))
            .OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt).ThenBy(task => task.Id)
            .Skip(skip)
            .Take(take)
            .Select(task => new { task.Id, task.CaseId })
            .ToListAsync(cancellationToken)).Select(row => (row.Id, row.CaseId))];

    public async Task<IReadOnlyList<WorkTask>> ListOpenTasksAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken) =>
        await db.Tasks.AsNoTracking()
            .Where(task => (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved || task.Status == WorkTaskStatus.Suspended)
                && (definitionKey == null || task.DefinitionKey == definitionKey)
                && (queueCode == null || task.QueueCode == queueCode))
            .OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<(string DefinitionKey, string QueueCode, int Ready, int Held)>> QueueCountsAsync(CancellationToken cancellationToken) =>
        [.. (await db.Tasks.AsNoTracking()
            .Where(task => task.QueueCode != null && (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved))
            .GroupBy(task => new { task.DefinitionKey, task.QueueCode })
            .Select(group => new
            {
                group.Key.DefinitionKey,
                group.Key.QueueCode,
                Ready = group.Count(task => task.Status == WorkTaskStatus.Ready),
                Held = group.Count(task => task.Status == WorkTaskStatus.Reserved),
            })
            .ToListAsync(cancellationToken)).Select(row => (row.DefinitionKey, row.QueueCode!, row.Ready, row.Held))];

    public async Task<IReadOnlyList<(string Group, string Scope)>> GroupsOfAsync(Guid subject, CancellationToken cancellationToken) =>
        [.. (await db.Memberships.AsNoTracking().Where(membership => membership.Subject == subject).ToListAsync(cancellationToken))
            .Select(membership => (membership.Qualified, membership.Scope))];

    public async Task<IReadOnlyList<ManagerLink>> ManagersOfAsync(IReadOnlyCollection<Guid> subjects, CancellationToken cancellationToken)
    {
        if (subjects.Count == 0)
        {
            return [];
        }

        var ids = subjects.ToList();
        return await db.Managers.AsNoTracking()
            .Where(relation => ids.Contains(relation.Subject))
            .Select(relation => new ManagerLink(relation.Subject, relation.Source, relation.Relation, relation.Manager))
            .ToListAsync(cancellationToken);
    }

    public async Task ReplacePersonAsync(PersonRecord person, DateTime now, CancellationToken cancellationToken)
    {
        var row = await db.People.FirstOrDefaultAsync(candidate => candidate.Subject == person.Subject, cancellationToken);
        if (row is null)
        {
            db.People.Add(new Person(person.Subject, person.DisplayName, now));
        }
        else
        {
            row.DisplayName = person.DisplayName ?? row.DisplayName;
            row.UpdatedAt = now;
        }

        var memberships = await db.Memberships
            .Where(membership => membership.Source == person.Source && membership.Subject == person.Subject)
            .ToListAsync(cancellationToken);
        var wanted = person.Groups.Distinct().ToList();
        db.Memberships.RemoveRange(memberships.Where(membership => !wanted.Contains((membership.GroupCode, membership.Scope))));
        db.Memberships.AddRange(wanted
            .Where(group => !memberships.Any(membership => membership.GroupCode == group.Code && membership.Scope == group.Scope))
            .Select(group => new GroupMembership(person.Source, person.Subject, group.Code, group.Scope)));

        var managers = await db.Managers
            .Where(relation => relation.Source == person.Source && relation.Subject == person.Subject)
            .ToListAsync(cancellationToken);
        db.Managers.RemoveRange(managers.Where(relation => person.Managers.All(manager => manager.Relation != relation.Relation)));
        foreach (var manager in person.Managers.DistinctBy(manager => manager.Relation))
        {
            if (managers.FirstOrDefault(relation => relation.Relation == manager.Relation) is { } existing)
            {
                existing.Manager = manager.Manager;
            }
            else
            {
                db.Managers.Add(new ManagerRelation(person.Source, person.Subject, manager.Relation, manager.Manager));
            }
        }
    }

    public async Task<IReadOnlyList<Setting>> ListSettingsAsync(CancellationToken cancellationToken) =>
        await db.Settings.AsNoTracking().OrderBy(setting => setting.Owner).ThenBy(setting => setting.Key).ThenBy(setting => setting.Scope).ToListAsync(cancellationToken);

    public Task<Setting?> FindSettingAsync(string owner, string key, string scope, CancellationToken cancellationToken) =>
        db.Settings.FirstOrDefaultAsync(setting => setting.Owner == owner && setting.Key == key && setting.Scope == scope, cancellationToken);

    public void Add(Setting setting) => db.Settings.Add(setting);

    public void Remove(Setting setting) => db.Settings.Remove(setting);

    public async Task<IReadOnlyList<CalendarRecord>> ListCalendarsAsync(CancellationToken cancellationToken) =>
        await db.Calendars.AsNoTracking().OrderBy(calendar => calendar.Owner).ThenBy(calendar => calendar.Code).ToListAsync(cancellationToken);

    public Task<CalendarRecord?> FindCalendarAsync(string owner, string code, CancellationToken cancellationToken) =>
        db.Calendars.FirstOrDefaultAsync(calendar => calendar.Owner == owner && calendar.Code == code, cancellationToken);

    public void Add(CalendarRecord calendar) => db.Calendars.Add(calendar);

    public async Task<IReadOnlyList<(string Group, string Scope, Guid Subject)>> MembersOfAsync(IReadOnlyCollection<string> groups, CancellationToken cancellationToken)
    {
        if (groups.Count == 0)
        {
            return [];
        }

        var codes = groups.Select(group => group[(group.IndexOf(':', StringComparison.Ordinal) + 1)..]).Distinct().ToList();
        var rows = await db.Memberships.AsNoTracking()
            .Where(membership => codes.Contains(membership.GroupCode)
                && db.People.Any(person => person.Subject == membership.Subject && person.Active))
            .ToListAsync(cancellationToken);
        return [.. rows
            .Where(membership => groups.Contains(membership.Qualified))
            .Select(membership => (membership.Qualified, membership.Scope, membership.Subject))];
    }

    public async Task<RetentionSwept> DeleteExpiredAsync(
        DateTime historyBefore, DateTime technicalBefore, DateTime incidentsBefore, int trees, int rows, CancellationToken cancellationToken)
    {
        // A tree goes as a whole, and only when its root is closed: a call that still runs keeps its parent's history.
        var roots = await db.Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == null && @case.ClosedAt != null && @case.ClosedAt <= historyBefore)
            .OrderBy(@case => @case.ClosedAt)
            .Select(@case => @case.Id)
            .Take(trees)
            .ToListAsync(cancellationToken);
        var more = roots.Count == trees;
        var cases = 0;
        var caseRows = 0;
        if (roots.Count > 0)
        {
            // What hangs on the trees goes first, a bounded part in each statement: the record of one long case can be
            // larger than everything else of the pass. A pass that reaches its bound leaves the cases themselves
            // for the next one, which finds a closed tree with less on it and goes on.
            var doomed = db.Cases.Where(@case => roots.Contains(@case.RootCaseId));
            caseRows += await TrimAsync(db.History.Where(row => doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            caseRows += await TrimAsync(db.Tasks.Where(row => doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            caseRows += await TrimAsync(db.Jobs.Where(row => doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            caseRows += await TrimAsync(db.Timers.Where(row => doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            caseRows += await TrimAsync(db.KeptMessages.Where(row => row.CaseId != null && doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            caseRows += await TrimAsync(db.Incidents.Where(row => doomed.Any(@case => @case.Id == row.CaseId)), rows - caseRows, cancellationToken);
            if (caseRows >= rows)
            {
                more = true;
            }
            else
            {
                // Nothing hangs on them any more; the statements before the last one are there for a row that came in between.
                await using var transaction = db.Database.CurrentTransaction is null
                    ? await db.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                await db.Timers.Where(row => doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                await db.KeptMessages.Where(row => row.CaseId != null && doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                await db.Incidents.Where(row => doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                await db.History.Where(row => doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                await db.Jobs.Where(row => doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                await db.Tasks.Where(row => doomed.Any(@case => @case.Id == row.CaseId)).ExecuteDeleteAsync(cancellationToken);
                cases = await db.Cases.Where(@case => roots.Contains(@case.RootCaseId)).ExecuteDeleteAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
        }

        // The technical rows and the resolved incidents: the oldest first, up to the bound, each on the index of its time.
        var applied = await SweepAsync(
            db.AppliedRequests.Where(request => request.AppliedAt <= technicalBefore).OrderBy(request => request.AppliedAt).Select(request => (DateTime?)request.AppliedAt),
            until => db.AppliedRequests.Where(request => request.AppliedAt <= until),
            technicalBefore,
            rows,
            cancellationToken);
        var handled = await SweepAsync(
            db.Set<InboxMessage>().Where(message => message.HandledAtUtc <= technicalBefore).OrderBy(message => message.HandledAtUtc).Select(message => (DateTime?)message.HandledAtUtc),
            until => db.Set<InboxMessage>().Where(message => message.HandledAtUtc <= until),
            technicalBefore,
            rows,
            cancellationToken);
        var sent = await SweepAsync(
            db.Set<OutboxMessage>().Where(message => message.ProcessedAtUtc != null && message.ProcessedAtUtc <= technicalBefore).OrderBy(message => message.ProcessedAtUtc).Select(message => message.ProcessedAtUtc),
            until => db.Set<OutboxMessage>().Where(message => message.ProcessedAtUtc != null && message.ProcessedAtUtc <= until),
            technicalBefore,
            rows,
            cancellationToken);
        var resolved = await SweepAsync(
            db.Incidents.Where(incident => incident.Status != IncidentStatus.Open && incident.ResolvedAt != null && incident.ResolvedAt <= incidentsBefore)
                .OrderBy(incident => incident.ResolvedAt).Select(incident => incident.ResolvedAt),
            until => db.Incidents.Where(incident => incident.Status != IncidentStatus.Open && incident.ResolvedAt != null && incident.ResolvedAt <= until),
            incidentsBefore,
            rows,
            cancellationToken);
        return new RetentionSwept(
            cases, caseRows, applied.Deleted + handled.Deleted + sent.Deleted, resolved.Deleted, more || applied.More || handled.More || sent.More || resolved.More);
    }

    /// <summary>
    /// Deletes up to <paramref name="limit"/> of the rows, a statement for each part of <see cref="TrimPart"/> ids:
    /// no statement of the retention round is larger than that, whatever hangs on a tree.
    /// </summary>
    private async Task<int> TrimAsync<T>(IQueryable<T> rows, int limit, CancellationToken cancellationToken)
        where T : class
    {
        var deleted = 0;
        while (deleted < limit)
        {
            var part = Math.Min(TrimPart, limit - deleted);
            var ids = await rows.Select(row => EF.Property<Guid>(row, "Id")).Take(part).ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            deleted += await db.Set<T>().Where(row => ids.Contains(EF.Property<Guid>(row, "Id"))).ExecuteDeleteAsync(cancellationToken);
            if (ids.Count < part)
            {
                break;
            }
        }

        return deleted;
    }

    /// <summary>
    /// Deletes the oldest rows up to the time of the <paramref name="limit"/>-th one, or all of them when there are
    /// fewer. Rows of the very same moment go together, so a pass can take a few more than its bound.
    /// </summary>
    private static async Task<(int Deleted, bool More)> SweepAsync<T>(
        IQueryable<DateTime?> oldestFirst, Func<DateTime, IQueryable<T>> upTo, DateTime before, int limit, CancellationToken cancellationToken)
        where T : class
    {
        var cut = await oldestFirst.Skip(limit - 1).Take(1).FirstOrDefaultAsync(cancellationToken);
        return (await upTo(cut ?? before).ExecuteDeleteAsync(cancellationToken), cut is not null);
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public IReadOnlyList<BB.Domain.Error> Overflows() => db.Overflows();

    public bool IsConflict(Exception exception) => exception is DbUpdateConcurrencyException;

    // The message of the provider: ORA-00001 on Oracle, the constraint text on SQLite (the tests).
    public bool IsDuplicate(Exception exception) =>
        exception is DbUpdateException and not DbUpdateConcurrencyException
        && exception.InnerException?.Message is { } message
        && (message.Contains("ORA-00001", StringComparison.Ordinal) || message.Contains("UNIQUE constraint failed", StringComparison.Ordinal));

    public void Discard() => db.ChangeTracker.Clear();

    public async Task<Backlog> BacklogAsync(DateTime now, CancellationToken cancellationToken)
    {
        var due = db.Timers.AsNoTracking().Where(timer => timer.Status == TimerStatus.Pending && timer.DueAt <= now);
        var timersDue = await due.CountAsync(cancellationToken);
        DateTime? oldest = timersDue == 0 ? null : await due.MinAsync(timer => timer.DueAt, cancellationToken);
        var failed = await db.Timers.AsNoTracking().CountAsync(timer => timer.Status == TimerStatus.Failed, cancellationToken);
        var jobs = await db.Jobs.AsNoTracking()
            .Where(job => job.Status == WorkJobStatus.Ready || job.Status == WorkJobStatus.Waiting || job.Status == WorkJobStatus.Leased)
            .GroupBy(job => job.JobType)
            .Select(group => new { JobType = group.Key, Open = group.Count(), Oldest = group.Min(job => job.CreatedAt) })
            .ToListAsync(cancellationToken);
        var queues = await db.Tasks.AsNoTracking()
            .Where(task => task.QueueCode != null && task.Status == WorkTaskStatus.Ready)
            .GroupBy(task => new { task.DefinitionKey, task.QueueCode })
            .Select(group => new { group.Key.DefinitionKey, group.Key.QueueCode, Waiting = group.Count(), Oldest = group.Min(task => task.CreatedAt) })
            .ToListAsync(cancellationToken);
        var overdue = await db.Tasks.AsNoTracking().CountAsync(
            task => (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved) && task.DueAt != null && task.DueAt < now,
            cancellationToken);
        var incidents = await db.Incidents.AsNoTracking()
            .Where(incident => incident.Status == IncidentStatus.Open)
            .GroupBy(incident => incident.Kind)
            .Select(group => new { Kind = group.Key, Open = group.Count() })
            .ToListAsync(cancellationToken);
        var kept = await db.KeptMessages.AsNoTracking().CountAsync(cancellationToken);
        return new Backlog(
            now,
            timersDue,
            oldest,
            failed,
            [.. jobs.OrderBy(row => row.JobType, StringComparer.Ordinal).Select(row => new JobBacklog(row.JobType, row.Open, row.Oldest))],
            [.. queues.OrderBy(row => row.DefinitionKey, StringComparer.Ordinal).ThenBy(row => row.QueueCode, StringComparer.Ordinal)
                .Select(row => new QueueBacklog(row.DefinitionKey, row.QueueCode!, row.Waiting, row.Oldest))],
            overdue,
            [.. incidents.Select(row => new IncidentBacklog(row.Kind.ToString(), row.Open)).OrderBy(row => row.Kind, StringComparer.Ordinal)],
            kept);
    }
}
