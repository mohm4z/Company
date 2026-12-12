using System.Collections.Frozen;
using BB.Application.Messaging;
using BB.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Workflow.Application.Ports;
using Workflow.Application.Models;
using Workflow.Application.Cases;
using Workflow.Domain.Rules;
using Workflow.Domain.Data;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Directory;
using Workflow.Domain.Engine;

namespace Workflow.Infrastructure.Persistence;

/// <summary>The store over the service's own schema. The scoped context is the unit of work.</summary>
internal sealed class EfWorkflowStore(WorkflowDbContext db, IMessagePurge messagePurge, DefinitionCache definitions) : IWorkflowStore
{
    public async Task<OperationsStatusDto> OperationsStatusAsync(DateTime now, CancellationToken cancellationToken)
    {
        var due = await db.Timers.Where(t => t.Status == TimerStatus.Pending && t.DueAt <= now)
            .MinAsync(t => (DateTime?)t.DueAt, cancellationToken);
        var unpublished = await db.Set<OutboxMessage>().Where(m => m.ProcessedAtUtc == null)
            .MinAsync(m => (DateTime?)m.OccurredAtUtc, cancellationToken);
        var jobs = await db.Jobs.LongCountAsync(j => j.Status == WorkJobStatus.Ready || j.Status == WorkJobStatus.Waiting
            || j.Status == WorkJobStatus.Leased, cancellationToken);
        var incidents = await db.Incidents.LongCountAsync(i => i.Status == IncidentStatus.Open, cancellationToken);
        return new(now, Age(due), Age(unpublished), jobs, incidents);

        double Age(DateTime? since) => since.HasValue ? Math.Max(0, (now - since.Value).TotalSeconds) : 0;
    }

    public void Add(Definition definition) => db.Definitions.Add(definition);

    public void Remove(Definition definition) => db.Definitions.Remove(definition);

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

    public async Task<IReadOnlyList<Definition>> ListDefinitionsAsync(CancellationToken cancellationToken, CatalogCursor? after = null, int? take = null) =>
        await db.Definitions.AsNoTracking()
            .Where(d => after == null || string.Compare(d.Key, after.First) > 0 || (d.Key == after.First &&
                (string.Compare(d.Scope, after.Second) > 0 || (d.Scope == after.Second && d.Version < after.Version))))
            .OrderBy(d => d.Key).ThenBy(d => d.Scope).ThenByDescending(d => d.Version)
            .Take(take ?? int.MaxValue).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> PublishedKeysAsync(CancellationToken cancellationToken) =>
        await db.Definitions.Where(definition => definition.Status == DefinitionStatus.Published)
            .Select(definition => definition.Key).Distinct().ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> ClosedActorLedgersAsync(Guid rootId, CancellationToken cancellationToken) =>
        await db.Cases.AsNoTracking().Where(c => c.RootCaseId == rootId && c.Id != rootId && c.ClosedAt != null && c.StepActors.Length > 2)
            .Select(c => c.StepActors).ToListAsync(cancellationToken);

    public async Task<CaseWork?> LoadCaseAsync(Guid caseId, CancellationToken cancellationToken)
    {
        var target = await db.Cases.FirstOrDefaultAsync(candidate => candidate.Id == caseId, cancellationToken);
        if (target is null)
        {
            return null;
        }

        // The open cases of its tree come with it: a command on one of them may move its parent or stop its children.
        var others = await db.Cases
            .Where(candidate => candidate.RootCaseId == target.RootCaseId && candidate.Id != caseId && (candidate.Status == CaseStatus.Running || candidate.Status == CaseStatus.Suspended || candidate.Status == CaseStatus.Faulted))
            .ToListAsync(cancellationToken);
        // A closed target may have closed ancestors. Include its path so authorization
        // and the tree revision always use the original root.
        var ancestorId = target.ParentCaseId;
        while (ancestorId is { } id)
        {
            var ancestor = others.Find(member => member.Id == id);
            if (ancestor is null)
            {
                ancestor = await db.Cases.SingleAsync(member => member.Id == id, cancellationToken);
                others.Add(ancestor);
            }

            ancestorId = ancestor.ParentCaseId;
        }

        var members = others.Append(target)
            .OrderBy(member => member.Depth).ThenBy(member => member.StartedAt).ThenBy(member => member.BranchCode, StringComparer.Ordinal)
            .ToList();
        var works = new Dictionary<Guid, CaseWork>();
        foreach (var member in members)
        {
            works[member.Id] = await WorkOfAsync(member, cancellationToken);
        }

        foreach (var member in members)
        {
            if (member.ParentCaseId is { } parentId && works.TryGetValue(parentId, out var parent))
            {
                parent.Attach(works[member.Id]);
            }
        }

        return works[caseId];
    }

    private async Task<CaseWork> WorkOfAsync(WorkflowCase @case, CancellationToken cancellationToken)
    {
        var caseId = @case.Id;
        var tasks = await db.Tasks
            .Where(task => task.CaseId == caseId && (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved || task.Status == WorkTaskStatus.Suspended
                || (task.Status == WorkTaskStatus.Completed && task.StepVisit == @case.StepVisit)))
            .OrderBy(task => task.CreatedAt)
            .ToListAsync(cancellationToken);
        await ResolveLegacyCandidatesAsync(tasks, @case, cancellationToken);
        var jobs = await db.Jobs
            .Where(job => job.CaseId == caseId
                && (job.Status == WorkJobStatus.Ready || job.Status == WorkJobStatus.Waiting || job.Status == WorkJobStatus.Leased || job.Status == WorkJobStatus.Incident))
            .ToListAsync(cancellationToken);

        // A timer that was given up comes too: the incident about it can put it back.
        var timers = await db.Timers
            .Where(timer => timer.CaseId == caseId && (timer.Status == TimerStatus.Pending || timer.Status == TimerStatus.Held || timer.Status == TimerStatus.Failed))
            .ToListAsync(cancellationToken);
        var messages = await db.KeptMessages.Where(message => message.CaseId == caseId).ToListAsync(cancellationToken);
        var work = new CaseWork(@case, tasks, jobs, timers, messages);
        work.Adopt(await db.Incidents.Where(incident => incident.CaseId == caseId && incident.Status == IncidentStatus.Open).ToListAsync(cancellationToken));
        return work;
    }

    private async Task ResolveLegacyCandidatesAsync(IEnumerable<WorkTask> tasks, WorkflowCase member, CancellationToken cancellationToken)
    {
        var legacy = tasks.Where(task => task.Candidates.Any(candidate =>
            candidate.Kind == CandidateKind.Group && !candidate.ScopeResolved && !candidate.Value.Contains('@'))).ToList();
        if (legacy.Count == 0)
        {
            return;
        }

        var definition = definitions.Compile(await db.Definitions.FindAsync([member.DefinitionId], cancellationToken)
            ?? throw new InvalidOperationException("Missing pinned workflow definition."));
        foreach (var task in legacy)
        {
            if (definition.FindStep(task.Step)?.Task is not { } block)
            {
                continue;
            }

            ActorRule?[] rules = [block.Actors ?? definition.FindQueue(block.Queue)?.Audience, block.Fallback,
                .. block.Escalation.OrEmpty().Select(entry => entry.To)];
            var scoped = rules.OfType<ActorRule>().Where(rule => rule.EffectiveScoped)
                .SelectMany(rule => rule.Groups.OrEmpty()).Select(group => group.Qualified(definition.Owner)).ToHashSet(StringComparer.Ordinal);
            foreach (var candidate in task.Candidates.Where(candidate => candidate.Kind == CandidateKind.Group && !candidate.ScopeResolved && scoped.Contains(candidate.Value)))
            {
                candidate.ApplyLegacyScope(member.Scope);
            }
        }
    }

    public Task<Guid?> FindOpenCaseIdAsync(string openSlot, CancellationToken cancellationToken) =>
        db.Cases.Where(@case => @case.OpenSlot == openSlot).Select(@case => (Guid?)@case.Id).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> CaseIdOfTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
        db.Tasks.Where(task => task.Id == taskId).Select(task => (Guid?)task.CaseId).FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> CaseIdOfJobAsync(Guid jobId, CancellationToken cancellationToken) =>
        db.Jobs.Where(job => job.Id == jobId).Select(job => (Guid?)job.CaseId).FirstOrDefaultAsync(cancellationToken);

    public Task<bool> WasMoveRepairedAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents.AsNoTracking().AnyAsync(i => i.Id == incidentId && i.Kind == IncidentKind.MoveFailed
            && i.Status == IncidentStatus.Resolved && i.TriggerKind != null, cancellationToken);

    public Task<Guid?> CaseIdOfIncidentAsync(Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents.Where(incident => incident.Id == incidentId).Select(incident => (Guid?)incident.CaseId).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListIncidentsAsync(Guid? caseId, bool openOnly, int take, CancellationToken cancellationToken, WorkCursor? after = null) =>
        await db.Incidents.AsNoTracking()
            .Where(incident => (caseId == null || incident.CaseId == caseId) && (!openOnly || incident.Status == IncidentStatus.Open))
            .Where(i => after == null || i.LastSeenAt < after.At || (i.LastSeenAt == after.At && i.Id.CompareTo(after.Id) > 0))
            .OrderByDescending(incident => incident.LastSeenAt).ThenBy(i => i.Id).Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkJob>> ActivateJobsAsync(string jobType, string worker, DateTime now, DateTime until, int max, CancellationToken cancellationToken)
    {
        var open = await db.Jobs.AsNoTracking()
            .Where(job => job.JobType == jobType && job.Parked == null
                && db.Cases.Any(c => c.Id == job.CaseId && c.Status == CaseStatus.Running)
                && (job.Status == WorkJobStatus.Ready || (job.Status == WorkJobStatus.Leased && job.LeaseUntil <= now)))
            .OrderBy(job => job.CreatedAt)
            .Take(max)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);
        var taken = new List<WorkJob>(open.Count);
        foreach (var id in open)
        {
            // The eligibility is repeated on the row itself: of several workers that saw the job, one takes it.
            var token = Guid.NewGuid();
            var rows = await db.Jobs
                .Where(row => row.Id == id && row.Parked == null
                    && db.Cases.Any(c => c.Id == row.CaseId && c.Status == CaseStatus.Running)
                    && (row.Status == WorkJobStatus.Ready || (row.Status == WorkJobStatus.Leased && row.LeaseUntil <= now)))
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(row => row.Status, WorkJobStatus.Leased)
                        .SetProperty(row => row.LeaseOwner, worker)
                        .SetProperty(row => row.LeaseToken, (Guid?)token)
                        .SetProperty(row => row.LeaseUntil, (DateTime?)until)
                        .SetProperty(row => row.Version, row => row.Version + 1),
                    cancellationToken);
            if (rows == 1 && await db.Jobs.AsNoTracking().FirstOrDefaultAsync(row => row.Id == id && row.LeaseToken == token, cancellationToken) is { } job)
            {
                taken.Add(job);
            }
        }

        return taken;
    }

    public async Task<bool> ExtendJobAsync(Guid jobId, Guid leaseToken, DateTime now, DateTime until, CancellationToken cancellationToken) =>
        await db.Jobs
            .Where(row => row.Id == jobId && row.Status == WorkJobStatus.Leased && row.LeaseToken == leaseToken && row.LeaseUntil > now
                && db.Cases.Any(c => c.Id == row.CaseId && c.Status == CaseStatus.Running))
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
            var trace = System.Diagnostics.Activity.Current?.Id;
            if (trace is { Length: <= 128 })
            {
                if (member.IsNew || (isNew && ReferenceEquals(member, work)))
                {
                    db.Entry(member.Case).Property(row => row.TraceParent).CurrentValue = trace;
                }

                foreach (var entry in member.History)
                {
                    db.Entry(entry).Property(row => row.TraceParent).CurrentValue = trace;
                }
            }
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

    public Task<AppliedRequest?> FindReceiptAsync(string key, CancellationToken cancellationToken) =>
        db.AppliedRequests.AsNoTracking().SingleOrDefaultAsync(row => row.RequestKey == key, cancellationToken);

    public void Add(AppliedRequest request) => db.AppliedRequests.Add(request);

    public Task<bool> WasAppliedAsync(string requestKey, CancellationToken cancellationToken) =>
        db.AppliedRequests.AnyAsync(request => request.RequestKey == requestKey, cancellationToken);

    public async Task<IReadOnlyList<(Guid TimerId, Guid CaseId)>> ClaimDueTimersAsync(string owner, DateTime now, DateTime until, int batch, CancellationToken cancellationToken)
    {
        var due = await db.Timers.AsNoTracking()
            .Where(timer => timer.Status == TimerStatus.Pending && timer.DueAt <= now && (timer.LeaseUntil == null || timer.LeaseUntil <= now))
            .OrderBy(timer => timer.DueAt)
            .Take(batch)
            .Select(timer => new { timer.Id, timer.CaseId })
            .ToListAsync(cancellationToken);
        var claimed = new List<(Guid, Guid)>(due.Count);
        foreach (var timer in due)
        {
            // The eligibility is repeated on the row itself: a pod that read the same row a moment later takes none.
            var rows = await db.Timers
                .Where(row => row.Id == timer.Id && row.Status == TimerStatus.Pending && (row.LeaseUntil == null || row.LeaseUntil <= now))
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

    public Task ReleaseTimerAsync(Guid timerId, string owner, DateTime now, CancellationToken cancellationToken) =>
        db.Timers
            .Where(row => row.Id == timerId && row.LeaseOwner == owner && row.LeaseUntil > now && row.Status == TimerStatus.Pending)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.LeaseOwner, (string?)null)
                    .SetProperty(row => row.LeaseUntil, (DateTime?)null)
                    .SetProperty(row => row.Version, row => row.Version + 1),
                cancellationToken);

    public async Task<IReadOnlyList<KeptMessage>> DeferredMessagesAsync(int take, CancellationToken cancellationToken) =>
        await db.KeptMessages.AsNoTracking().Where(m => m.DeferredForCaseId != null && m.ExpiresAt == DateTime.MaxValue
                && db.Cases.Any(c => c.Id == m.DeferredForCaseId && c.Status == CaseStatus.Running)
                && db.Cases.Any(c => c.Id == m.CaseId && c.Status != CaseStatus.Suspended))
            .OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id).Take(take).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> RootsWithKeptMessagesAsync(DateTime now, int skip, int take, CancellationToken cancellationToken) =>
        await db.KeptMessages.AsNoTracking()
            .Where(m => m.CaseId != null && m.DeferredForCaseId == null && m.ExpiresAt > now
                && db.Cases.Any(c => c.Id == m.CaseId && c.Status == CaseStatus.Running))
            .GroupBy(m => m.CaseId!.Value)
            .Select(kept => new { Root = kept.Key, Oldest = kept.Min(m => m.ReceivedAt) })
            .OrderBy(row => row.Oldest).ThenBy(row => row.Root)
            .Skip(skip).Take(take)
            .Select(row => row.Root)
            .ToListAsync(cancellationToken);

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

    public Task<int> DeleteExpiredMessagesAsync(DateTime now, CancellationToken cancellationToken) =>
        db.KeptMessages.Where(message => db.KeptMessages.Where(due => due.ExpiresAt <= now)
            .OrderBy(due => due.ExpiresAt).ThenBy(due => due.Id).Take(200).Select(due => due.Id).Contains(message.Id))
            .ExecuteDeleteAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkflowCase>> ListCasesAsync(Guid? startedBy, int take, CancellationToken cancellationToken, WorkCursor? after = null) =>
        await db.Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == null && (startedBy == null || @case.StartedBy == startedBy))
            .Where(c => after == null || c.StartedAt < after.At || (c.StartedAt == after.At && c.Id.CompareTo(after.Id) > 0))
            .OrderByDescending(@case => @case.StartedAt).ThenBy(@case => @case.Id).Take(take)
            .ToListAsync(cancellationToken);

    public Task<bool> CompletedWorkInTreeAsync(Guid root, Guid subject, CancellationToken cancellationToken) =>
        db.Tasks.AnyAsync(task => task.CompletedBy == subject && db.Cases.Any(member => member.Id == task.CaseId && member.RootCaseId == root), cancellationToken);

    public async Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid caseId, long after, int take, CancellationToken cancellationToken) =>
        await db.History.AsNoTracking().Where(line => line.CaseId == caseId && line.Seq > after)
            .OrderBy(line => line.Seq).Take(take).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkTask>> TasksOfCaseAsync(Guid caseId, CancellationToken cancellationToken) =>
        await db.Tasks.AsNoTracking().Where(task => task.CaseId == caseId).OrderBy(task => task.CreatedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WorkTask>> ListTasksAsync(TaskView view, Actor actor, int take, CancellationToken cancellationToken, WorkCursor? after = null)
    {
        var id = actor.Id.ToString("D");
        var groups = actor.Groups.ToList();
        var permissions = actor.Permissions.ToList();
        var tasks = view == TaskView.Mine
            ? db.Tasks.Where(task => task.Status == WorkTaskStatus.Reserved && task.Assignee == actor.Id)
            : db.Tasks.Where(task => task.Status == WorkTaskStatus.Ready && task.Candidates.Any(candidate =>
                (candidate.Kind == CandidateKind.User && candidate.Value == id)
                || (candidate.Kind == CandidateKind.Group && groups.Contains(candidate.Value))
                || (candidate.Kind == CandidateKind.Permission && permissions.Contains(candidate.Value))));
        if (after is not null)
        {
            tasks = tasks.Where(t => t.Priority < after.Priority || (t.Priority == after.Priority && (t.CreatedAt > after.At
                || (t.CreatedAt == after.At && t.Id.CompareTo(after.Id) > 0))));
        }
        var ordered = tasks.AsNoTracking().OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt).ThenBy(task => task.Id);
        if (view == TaskView.Mine)
        {
            return await ordered.Take(take).ToListAsync(cancellationToken);
        }

        var found = new List<WorkTask>(take);
        for (var offset = 0; found.Count < take; offset += take)
        {
            var page = await ordered.Skip(offset).Take(take).ToListAsync(cancellationToken);
            foreach (var group in page.Where(task => task.Candidates.Any(candidate =>
                candidate.Kind == CandidateKind.Group && !candidate.ScopeResolved && !candidate.Value.Contains('@'))).GroupBy(task => task.CaseId))
            {
                var member = await db.Cases.AsNoTracking().SingleAsync(row => row.Id == group.Key, cancellationToken);
                await ResolveLegacyCandidatesAsync(group, member, cancellationToken);
            }

            found.AddRange(page.Where(task => task.Candidates.Any(candidate => candidate.Kind switch
            {
                CandidateKind.Group => candidate.GroupKeys().Any(actor.Groups.Contains),
                CandidateKind.User => candidate.Value == id,
                CandidateKind.Permission => actor.Permissions.Contains(candidate.Value),
                _ => false,
            })).Take(take - found.Count));
            if (page.Count < take)
            {
                break;
            }
        }

        return found;
    }

    public void Add(MigrationPlan plan) => db.MigrationPlans.Add(plan);

    public void Add(MigrationRefusal refusal) => db.MigrationRefusals.Add(refusal);

    public Task<MigrationPlan?> FindMigrationAsync(Guid id, CancellationToken cancellationToken) =>
        db.MigrationPlans.FirstOrDefaultAsync(plan => plan.Id == id, cancellationToken);

    public async Task<IReadOnlyList<MigrationPlan>> ListMigrationsAsync(int take, CancellationToken cancellationToken, WorkCursor? after = null) =>
        await db.MigrationPlans.AsNoTracking()
            .Where(p => after == null || p.CreatedAt < after.At || (p.CreatedAt == after.At && p.Id.CompareTo(after.Id) > 0))
            .OrderByDescending(plan => plan.CreatedAt).ThenBy(p => p.Id).Take(take).ToListAsync(cancellationToken);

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

    public async Task<IReadOnlyDictionary<string, QueueDeclaration>> QueuePoliciesAsync(string definitionKey, string scope, IReadOnlyCollection<string> queues, CancellationToken cancellationToken)
    {
        var policies = new Dictionary<string, QueueDeclaration>(StringComparer.Ordinal);
        if (queues.Count == 0) return policies;
        var versions = db.Definitions.AsNoTracking().Where(d => d.Key == definitionKey && d.Scope == scope && d.Status != DefinitionStatus.Draft)
            .OrderByDescending(d => d.Version).AsAsyncEnumerable();
        await foreach (var version in versions.WithCancellation(cancellationToken))
        {
            foreach (var queue in definitions.Compile(version).Document.Queues.OrEmpty().Where(q => queues.Contains(q.Code)))
            {
                policies.TryAdd(queue.Code, queue);
            }
            if (policies.Count == queues.Count) break;
        }
        return policies;
    }

    private sealed record LedgerLoad(Guid Person, DateTime LastAllocation);

    public async Task<IReadOnlyDictionary<Guid, QueueLoad>> QueueLoadsAsync(string definitionKey, string scope, string queueCode, CancellationToken cancellationToken)
    {
        var rows = await db.Tasks.AsNoTracking()
            .Where(task => task.DefinitionKey == definitionKey && task.QueueCode == queueCode && task.Assignee != null
                && db.Cases.Any(c => c.Id == task.CaseId && db.Definitions.Any(d => d.Id == c.DefinitionId && d.Scope == scope)))
            .GroupBy(task => task.Assignee)
            .Select(group => new
            {
                Person = group.Key,
                Held = group.Count(task => task.Status == WorkTaskStatus.Reserved),
                Last = group.Max(task => task.AssignedAt),
            })
            .ToListAsync(cancellationToken);
        var loads = rows.ToDictionary(row => row.Person!.Value, row => new QueueLoad(row.Held, row.Last));
        if (db.Database.IsOracle())
        {
            var ledger = await db.Database.SqlQuery<LedgerLoad>($"""
                SELECT PERSON AS "Person", LAST_ALLOCATED_AT AS "LastAllocation"
                FROM WORKFLOW.QUEUE_LEDGER WHERE DEF_KEY={definitionKey} AND DEF_SCOPE={scope} AND QUEUE_CODE={queueCode}
                """).ToListAsync(cancellationToken);
            foreach (var row in ledger)
            {
                var previous = loads.GetValueOrDefault(row.Person);
                loads[row.Person] = previous with { LastAllocatedAt = row.LastAllocation };
            }
        }
        return loads;
    }

    public async Task<IReadOnlyList<(Guid TaskId, Guid CaseId)>> TasksAwaitingAllocationAsync(int take, CancellationToken cancellationToken)
    {
        var waiting = db.Tasks.AsNoTracking()
            .Where(task => task.AwaitsAllocation && task.Status == WorkTaskStatus.Ready
                && db.Cases.Any(@case => @case.Id == task.CaseId && @case.Status == CaseStatus.Running));
        var queues = await waiting.Select(task => new { task.DefinitionKey, task.QueueCode }).Distinct().ToListAsync(cancellationToken);
        var result = new List<(Guid TaskId, Guid CaseId)>();
        foreach (var queue in queues)
        {
            var rows = await waiting.Where(task => task.DefinitionKey == queue.DefinitionKey && task.QueueCode == queue.QueueCode)
                .OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt).ThenBy(task => task.Id)
                .Take(take).Select(task => new { task.Id, task.CaseId }).ToListAsync(cancellationToken);
            result.AddRange(rows.Select(row => (row.Id, row.CaseId)));
        }

        return result;
    }

    public async Task<IReadOnlyList<WorkTask>> ListOpenTasksAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken, WorkCursor? after = null) =>
        await db.Tasks.AsNoTracking()
            .Where(task => (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved || task.Status == WorkTaskStatus.Suspended)
                && (definitionKey == null || task.DefinitionKey == definitionKey)
                && (queueCode == null || task.QueueCode == queueCode))
            .Where(t => after == null || t.Priority < after.Priority || (t.Priority == after.Priority && (t.CreatedAt > after.At
                || (t.CreatedAt == after.At && t.Id.CompareTo(after.Id) > 0))))
            .OrderByDescending(task => task.Priority).ThenBy(task => task.CreatedAt).ThenBy(t => t.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<(string DefinitionKey, string Scope, string QueueCode, int Ready, int Held)>> QueueCountsAsync(CancellationToken cancellationToken) =>
        [.. (await db.Tasks.AsNoTracking()
            .Where(task => task.QueueCode != null && (task.Status == WorkTaskStatus.Ready || task.Status == WorkTaskStatus.Reserved))
            .Join(db.Cases, task => task.CaseId, c => c.Id, (task, c) => new { task, c.Scope })
            .GroupBy(row => new { row.task.DefinitionKey, row.Scope, row.task.QueueCode }, row => row.task)
            .Select(group => new
            {
                group.Key.DefinitionKey,
                group.Key.QueueCode,
                group.Key.Scope,
                Ready = group.Count(task => task.Status == WorkTaskStatus.Ready),
                Held = group.Count(task => task.Status == WorkTaskStatus.Reserved),
            })
            .ToListAsync(cancellationToken)).Select(row => (row.DefinitionKey, row.Scope, row.QueueCode!, row.Ready, row.Held))];

    public async Task<IReadOnlySet<string>> GroupsOfAsync(Guid subject, CancellationToken cancellationToken) =>
        (await db.Memberships.AsNoTracking().Where(membership => membership.Subject == subject).ToListAsync(cancellationToken))
            .SelectMany(membership => new[] { membership.Qualified, membership.Qualified + "@" + membership.Scope })
            .ToFrozenSet(StringComparer.Ordinal);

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

    private IQueryable<Person> Absent(DateTime now) => db.People.Where(person => !person.Active ||
        (person.AwayFrom != null && person.AwayFrom <= now && (person.AwayUntil == null || now < person.AwayUntil)));

    public async Task<IReadOnlyDictionary<Guid, DateTime>> AbsentPeopleAsync(DateTime now, CancellationToken cancellationToken) =>
        await Absent(now).AsNoTracking().Select(person => new { person.Subject, Since = person.Active
            ? person.AwayFrom!.Value : (person.InactiveSince ?? person.UpdatedAt) })
            .ToDictionaryAsync(person => person.Subject, person => person.Since, cancellationToken);

    public async Task<IReadOnlyList<(Guid Task, Guid Case, Guid Holder)>> AbsentTasksAsync(
        DateTime now, int offset, int take, CancellationToken cancellationToken) =>
        [.. (await db.Tasks.AsNoTracking().Where(task => task.QueueCode != null && task.Status == WorkTaskStatus.Reserved
                && Absent(now).Any(person => task.Assignee == person.Subject))
            .OrderBy(task => task.CreatedAt).ThenBy(task => task.Id).Skip(offset).Take(take)
            .Select(task => new { task.Id, task.CaseId, Holder = task.Assignee!.Value }).ToListAsync(cancellationToken))
            .Select(task => (task.Id, task.CaseId, task.Holder))];

    public async Task<T> WithRootLockAsync<T>(Guid caseId, int waitSeconds, Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        if (!db.Database.IsOracle()) return await operation();
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var root = await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => (Guid?)c.RootCaseId).SingleOrDefaultAsync(cancellationToken);
        if (root.HasValue)
        {
            // Oracle's WAIT accepts an integer literal. Only the validated configuration is embedded; the root id is bound.
            var sql = System.Runtime.CompilerServices.FormattableStringFactory.Create(
                "SELECT ID AS \"Value\" FROM WORKFLOW.CASES WHERE ID = {0} FOR UPDATE WAIT " + waitSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), root.Value);
            await db.Database.SqlQuery<Guid>(sql).ToListAsync(cancellationToken);
        }

        var result = await operation();
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<bool> WithPersonLockAsync(Guid subject, Func<Task<bool>> operation, CancellationToken cancellationToken)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        if (db.Database.IsOracle())
        {
            // The holder can return from absence during a scan. Serialize this decision with directory updates.
            await db.People.FromSqlInterpolated($"SELECT * FROM WORKFLOW.PEOPLE WHERE SUBJECT = {subject} FOR UPDATE")
                .AsNoTracking().ToListAsync(cancellationToken);
        }

        var changed = await operation();
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return changed;
    }

    public Task<Person?> FindPersonAsync(Guid subject, CancellationToken cancellationToken) =>
        db.People.FirstOrDefaultAsync(candidate => candidate.Subject == subject, cancellationToken);

    public async Task ReplacePersonAsync(PersonRecord person, DateTime now, CancellationToken cancellationToken)
    {
        var row = await db.People.FirstOrDefaultAsync(candidate => candidate.Subject == person.Subject, cancellationToken);
        if (row is null)
        {
            db.People.Add(new Person(person.Subject, person.DisplayName, now));
        }
        else
        {
            if (!row.Active) row.InactiveSince ??= row.UpdatedAt;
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

    public async Task<IReadOnlyList<Setting>> ListSettingsAsync(CancellationToken cancellationToken, string? owner = null, CatalogCursor? after = null, int? take = null) =>
        await db.Settings.AsNoTracking().Where(s => owner == null || s.Owner == owner)
            .Where(s => after == null || string.Compare(s.Owner, after.First) > 0 || (s.Owner == after.First &&
                (string.Compare(s.Key, after.Second) > 0 || (s.Key == after.Second && string.Compare(s.Scope, after.Third) > 0))))
            .OrderBy(s => s.Owner).ThenBy(s => s.Key).ThenBy(s => s.Scope).Take(take ?? int.MaxValue).ToListAsync(cancellationToken);

    public Task<Setting?> FindSettingAsync(string owner, string key, string scope, CancellationToken cancellationToken) =>
        db.Settings.FirstOrDefaultAsync(setting => setting.Owner == owner && setting.Key == key && setting.Scope == scope, cancellationToken);

    public void Add(Setting setting) => db.Settings.Add(setting);

    public void Remove(Setting setting) => db.Settings.Remove(setting);

    public async Task<IReadOnlyList<CalendarRecord>> ListCalendarsAsync(CancellationToken cancellationToken, CatalogCursor? after = null, int? take = null) =>
        await db.Calendars.AsNoTracking()
            .Where(c => after == null || string.Compare(c.Owner, after.First) > 0 || (c.Owner == after.First && string.Compare(c.Code, after.Second) > 0))
            .OrderBy(c => c.Owner).ThenBy(c => c.Code).Take(take ?? int.MaxValue).ToListAsync(cancellationToken);

    public Task<CalendarRecord?> FindCalendarAsync(string owner, string code, CancellationToken cancellationToken) =>
        db.Calendars.FirstOrDefaultAsync(calendar => calendar.Owner == owner && calendar.Code == code, cancellationToken);

    public void Add(CalendarRecord calendar) => db.Calendars.Add(calendar);

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<Guid>>> MembersOfAsync(IReadOnlyCollection<string> groups, CancellationToken cancellationToken)
    {
        if (groups.Count == 0)
        {
            return new Dictionary<string, IReadOnlyList<Guid>>();
        }

        var codes = groups.Select(group => group[(group.IndexOf(':', StringComparison.Ordinal) + 1)..]).Distinct().ToList();
        var rows = await db.Memberships.AsNoTracking()
            .Where(membership => codes.Contains(membership.GroupCode)
                && db.People.Any(person => person.Subject == membership.Subject && person.Active))
            .ToListAsync(cancellationToken);
        return rows
            .Where(membership => groups.Contains(membership.Qualified))
            .SelectMany(membership => new[]
            {
                (Key: membership.Qualified, membership.Subject),
                (Key: membership.Qualified + "@" + membership.Scope, membership.Subject),
            })
            .GroupBy(membership => membership.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, IReadOnlyList<Guid> (group) => [.. group.Select(membership => membership.Subject).Distinct().Order()], StringComparer.Ordinal);
    }

    public async Task<RetentionSwept> DeleteExpiredAsync(DateTime historyBefore, DateTime technicalBefore, DateTime incidentsBefore, int trees, CancellationToken cancellationToken)
    {
        // A tree goes as a whole, and only when its root is closed: a call that still runs keeps its parent's history.
        var roots = await db.Cases.AsNoTracking()
            .Where(@case => @case.ParentCaseId == null && @case.ClosedAt != null && @case.ClosedAt <= historyBefore)
            .OrderBy(@case => @case.ClosedAt)
            .Select(@case => @case.Id)
            .Take(trees)
            .ToListAsync(cancellationToken);
        var cases = 0;
        if (roots.Count > 0)
        {
            await using var transaction = db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync(cancellationToken)
                : null;
            var doomed = db.Cases.Where(@case => roots.Contains(@case.RootCaseId));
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

        var technical = await db.AppliedRequests.Where(request => request.AppliedAt < technicalBefore)
            .OrderBy(request => request.AppliedAt).ThenBy(request => request.RequestKey)
            .Take(trees).ExecuteDeleteAsync(cancellationToken);
        technical += await messagePurge.DeleteHandledInboxAsync(technicalBefore, trees, cancellationToken);
        technical += await messagePurge.DeleteProcessedOutboxAsync(technicalBefore, trees, cancellationToken);
        var incidents = await db.Incidents
            .Where(incident => incident.Status != IncidentStatus.Open && incident.ResolvedAt != null && incident.ResolvedAt < incidentsBefore)
            .OrderBy(incident => incident.ResolvedAt).ThenBy(incident => incident.Id).Take(trees)
            .ExecuteDeleteAsync(cancellationToken);
        return new RetentionSwept(cases, technical, incidents);
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException error) when (error.Entries.Any(e => e.Entity is Definition)
            && db.ChangeTracker.Entries<Definition>().Any(e => e.State == EntityState.Modified && e.Entity.Status == DefinitionStatus.Published))
        {
            throw new DefinitionConflictException(error);
        }
        catch (DbUpdateException error) when (error.GetBaseException() is Oracle.ManagedDataAccess.Client.OracleException { Number: 1 } duplicate
            && (duplicate.Message.Contains("UX_DEFINITIONS_KEY_VERSION", StringComparison.Ordinal)
                || duplicate.Message.Contains("UX_DEFINITIONS_LIVE_SLOT", StringComparison.Ordinal)))
        {
            throw new DefinitionConflictException(error);
        }
        catch (DbUpdateException error) when (error.GetBaseException() is Oracle.ManagedDataAccess.Client.OracleException { Number: 1 } duplicate
            && duplicate.Message.Contains("UX_CASES_OPEN_SLOT", StringComparison.Ordinal))
        {
            throw new OpenCaseExistsException(error);
        }
        catch (DbUpdateException error) when (error.GetBaseException() is Oracle.ManagedDataAccess.Client.OracleException oracle
            && oracle.Errors.Cast<Oracle.ManagedDataAccess.Client.OracleError>().Any(item => item.Number == 20041))
        {
            throw new QueueCapacityException(error);
        }
    }

    public void EnsureFits() => db.EnsureFits();

    public void Discard() => db.ChangeTracker.Clear();
}
