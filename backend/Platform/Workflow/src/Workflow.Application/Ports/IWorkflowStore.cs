using Workflow.Application.Models;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Engine;

namespace Workflow.Application.Ports;

public enum TaskView
{
    /// <summary>The tasks the person holds.</summary>
    Mine,

    /// <summary>The Ready tasks the person is a candidate of.</summary>
    Available,
}

/// <summary>A person's row of the directory as a client system sends it.</summary>
public sealed record PersonRecord(
    string Source,
    Guid Subject,
    string? DisplayName,
    IReadOnlyList<(string Code, string Scope)> Groups,
    IReadOnlyList<(string Relation, Guid Manager)> Managers);

/// <summary>
/// Everything the service keeps. One instance is one unit of work: what a use case adds or changes is written by
/// <see cref="SaveAsync"/> in one transaction, together with the events of the outbox.
/// </summary>
public interface IWorkflowStore
{
    void Add(Definition definition);

    Task<Definition?> FindDefinitionAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The published version of a key at a scope.</summary>
    Task<Definition?> FindLiveDefinitionAsync(string key, string scope, CancellationToken cancellationToken);

    Task<Definition?> FindDefinitionVersionAsync(string key, string scope, int version, CancellationToken cancellationToken);

    /// <summary>The newest version of a key at a scope, whatever its status.</summary>
    Task<Definition?> FindNewestDefinitionAsync(string key, string scope, CancellationToken cancellationToken);

    /// <summary>The owner under which a key already exists, or null.</summary>
    Task<string?> OwnerOfKeyAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<Definition>> ListDefinitionsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<string>> PublishedKeysAsync(CancellationToken cancellationToken);

    /// <summary>True when the key has this version number, published or retired, at some scope.</summary>
    Task<bool> HasUsableVersionAsync(string key, int version, CancellationToken cancellationToken);

    /// <summary>A case with the open cases of its tree and their open work, ready for the engine.</summary>
    Task<CaseWork?> LoadCaseAsync(Guid caseId, CancellationToken cancellationToken);

    /// <summary>The same tree for a read: nothing of it is tracked, so nothing of it is saved.</summary>
    Task<CaseWork?> ReadCaseAsync(Guid caseId, CancellationToken cancellationToken);

    Task<Guid?> FindOpenCaseIdAsync(string openSlot, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfTaskAsync(Guid taskId, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfJobAsync(Guid jobId, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfIncidentAsync(Guid incidentId, CancellationToken cancellationToken);

    /// <summary>The incidents, the newest first: of one case or of all, the open ones or every one.</summary>
    Task<IReadOnlyList<Incident>> ListIncidentsAsync(Guid? caseId, bool openOnly, int take, CancellationToken cancellationToken);

    /// <summary>
    /// A worker takes jobs of one type for a while: the ones that are offered, and the ones whose lease ran out.
    /// Of several workers that ask at the same moment, one gets each job.
    /// </summary>
    Task<IReadOnlyList<WorkJob>> ActivateJobsAsync(string jobType, string worker, Func<DateTime> clock, TimeSpan lease, int max, CancellationToken cancellationToken);

    /// <summary>The worker that holds the lease keeps the job longer. False when the lease is no longer its own.</summary>
    Task<bool> ExtendJobAsync(Guid jobId, Guid leaseToken, DateTime now, DateTime until, CancellationToken cancellationToken);

    /// <summary>Hands over what the engine made in one command: a new case, new tasks and jobs, history lines.</summary>
    void Track(CaseWork work, bool isNew);

    /// <summary>The messages kept for a business key that has no case yet, tracked: the case that opens takes them over.</summary>
    Task<IReadOnlyList<KeptMessage>> KeptForKeyAsync(string definitionKey, string scope, string businessKey, CancellationToken cancellationToken);

    void Add(KeptMessage message);

    void Add(AppliedRequest request);

    /// <summary>Adds a receipt unless this unit of work holds one of its key already.</summary>
    void Keep(AppliedRequest request);

    /// <summary>The receipt of a request that was applied before, or null.</summary>
    Task<AppliedRequest?> FindAppliedAsync(string requestKey, CancellationToken cancellationToken);

    /// <summary>Whether a request of this key was applied before: a second delivery changes nothing.</summary>
    Task<bool> WasAppliedAsync(string requestKey, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the due timers for this round, each with one conditional update: of several pods that see the same row,
    /// one gets it. A lease that ran out is free again.
    /// </summary>
    Task<IReadOnlyList<(Guid TimerId, Guid CaseId)>> ClaimDueTimersAsync(string owner, DateTime now, DateTime until, int batch, CancellationToken cancellationToken);

    /// <summary>Frees a timer for the next round. Only the claim that holds it frees it.</summary>
    Task ReleaseTimerAsync(Guid timerId, string owner, CancellationToken cancellationToken);

    /// <summary>
    /// Counts a failed attempt of the round that holds the timer: it waits longer each time. The last allowed attempt
    /// is not written here: the caller gives the timer up through the engine, which writes the failure and its
    /// incident together. A claim that no longer holds the timer changes nothing.
    /// </summary>
    Task<TimerPostponement> PostponeTimerAsync(Guid timerId, string owner, DateTime now, TimeSpan backoff, TimeSpan maxBackoff, int maxAttempts, string error, CancellationToken cancellationToken);

    /// <summary>
    /// The roots that hold kept messages which have not expired, the longest kept first: a page of them, so that a
    /// pass is bounded and the next pass goes on where this one stopped.
    /// </summary>
    Task<IReadOnlyList<Guid>> TreesWithKeptMessagesAsync(DateTime now, int skip, int take, CancellationToken cancellationToken);

    /// <summary>The business keys that have kept messages and no case yet.</summary>
    Task<IReadOnlyList<(string DefinitionKey, string Scope, string BusinessKey)>> KeysWithKeptMessagesAsync(int take, CancellationToken cancellationToken);

    Task<int> DeleteExpiredMessagesAsync(DateTime now, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkflowCase>> ListCasesAsync(Guid? startedBy, int take, CancellationToken cancellationToken);

    /// <summary>
    /// The root cases a person may read, by the grants of <c>CaseEngine.MayRead</c>: the ones of a tree they started
    /// a case in, hold an open task in, are a candidate of an open task in or completed a task in; the ones of these
    /// definitions; the ones of <paramref name="scoped"/>, a definition at one scope (a rule that is `scoped`); and
    /// the ones of <paramref name="managed"/>, a definition whose rule names the manager of the starter, started by
    /// someone the person manages in that source and relation.
    /// </summary>
    Task<IReadOnlyList<WorkflowCase>> ListReadableCasesAsync(
        Actor actor,
        IReadOnlyCollection<Guid> definitions,
        IReadOnlyCollection<(Guid Definition, string Scope)> scoped,
        IReadOnlyCollection<(Guid Definition, string Source, string Relation)> managed,
        int take,
        CancellationToken cancellationToken);

    /// <summary>True when the person completed a task of the tree of this root case.</summary>
    Task<bool> CompletedInTreeAsync(Guid rootCaseId, Guid person, CancellationToken cancellationToken);

    /// <summary>The record of a case in order: up to <paramref name="take"/> lines after the one numbered <paramref name="after"/>.</summary>
    Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid caseId, long after, int take, CancellationToken cancellationToken);

    /// <summary>One task as it is stored, open or closed; not tracked.</summary>
    Task<WorkTask?> FindTaskAsync(Guid taskId, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkTask>> ListTasksAsync(TaskView view, Actor actor, int take, CancellationToken cancellationToken);

    void Add(MigrationPlan plan);

    void Add(MigrationRefusal refusal);

    /// <summary>A migration plan, tracked.</summary>
    Task<MigrationPlan?> FindMigrationAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The migration plans, the newest first.</summary>
    Task<IReadOnlyList<MigrationPlan>> ListMigrationsAsync(int take, CancellationToken cancellationToken);

    Task<IReadOnlyList<MigrationRefusal>> ListMigrationRefusalsAsync(Guid planId, int take, CancellationToken cancellationToken);

    /// <summary>The plans the migration round works on.</summary>
    Task<IReadOnlyList<Guid>> RunningMigrationsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The roots of the trees that have an open case on a version of a definition; with a plan, without the trees
    /// that plan refused.
    /// </summary>
    Task<IReadOnlyList<Guid>> TreesToMoveAsync(Guid fromDefinitionId, Guid? planId, int take, CancellationToken cancellationToken);

    /// <summary>What each person has of one queue: the tasks they hold, and when one of its tasks was last given to them.</summary>
    Task<IReadOnlyDictionary<Guid, QueueLoad>> QueueLoadsAsync(string definitionKey, string queueCode, CancellationToken cancellationToken);

    /// <summary>The tasks of push queues that have nobody yet, in running cases: the most urgent first.</summary>
    /// <summary>The push queues that have a task waiting for a person, each by its definition key and its code.</summary>
    Task<IReadOnlyList<(string DefinitionKey, string QueueCode)>> QueuesAwaitingAllocationAsync(CancellationToken cancellationToken);

    /// <summary>The waiting tasks of one queue, the most urgent first, behind the first <paramref name="skip"/> of them.</summary>
    Task<IReadOnlyList<(Guid TaskId, Guid CaseId)>> TasksAwaitingAllocationAsync(
        string definitionKey, string queueCode, int skip, int take, CancellationToken cancellationToken);

    /// <summary>The open tasks, the most urgent first: every one, or those of one definition, or of one of its queues.</summary>
    Task<IReadOnlyList<WorkTask>> ListOpenTasksAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken);

    /// <summary>How many tasks wait in each queue and how many are held, by definition key and queue code.</summary>
    Task<IReadOnlyList<(string DefinitionKey, string QueueCode, int Ready, int Held)>> QueueCountsAsync(CancellationToken cancellationToken);

    /// <summary>The groups (`source:CODE`) of a person, each with the scope of the membership.</summary>
    Task<IReadOnlyList<(string Group, string Scope)>> GroupsOfAsync(Guid subject, CancellationToken cancellationToken);

    Task<IReadOnlyList<ManagerLink>> ManagersOfAsync(IReadOnlyCollection<Guid> subjects, CancellationToken cancellationToken);

    /// <summary>Replaces what one client system says about a person.</summary>
    Task ReplacePersonAsync(PersonRecord person, DateTime now, CancellationToken cancellationToken);

    /// <summary>Every setting; the table is small and the services choose from it.</summary>
    Task<IReadOnlyList<Setting>> ListSettingsAsync(CancellationToken cancellationToken);

    /// <summary>One setting, tracked.</summary>
    Task<Setting?> FindSettingAsync(string owner, string key, string scope, CancellationToken cancellationToken);

    void Add(Setting setting);

    void Remove(Setting setting);

    Task<IReadOnlyList<CalendarRecord>> ListCalendarsAsync(CancellationToken cancellationToken);

    /// <summary>One calendar, tracked.</summary>
    Task<CalendarRecord?> FindCalendarAsync(string owner, string code, CancellationToken cancellationToken);

    void Add(CalendarRecord calendar);

    /// <summary>The active people of these groups (`source:CODE`), each with the scope of the membership.</summary>
    Task<IReadOnlyList<(string Group, string Scope, Guid Subject)>> MembersOfAsync(IReadOnlyCollection<string> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes what is no longer kept, a bounded part for each call: the closed trees that closed before
    /// <paramref name="historyBefore"/> with everything of theirs, the technical rows (applied requests, handled
    /// commands, sent events) older than <paramref name="technicalBefore"/>, and the incidents resolved before
    /// <paramref name="incidentsBefore"/>. One call looks at up to <paramref name="trees"/> trees and deletes about
    /// <paramref name="rows"/> rows of each kind at most, the oldest first; <see cref="RetentionSwept.More"/> says
    /// that a bound was reached and another call finds more.
    /// </summary>
    Task<RetentionSwept> DeleteExpiredAsync(
        DateTime historyBefore, DateTime technicalBefore, DateTime incidentsBefore, int trees, int rows, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The texts waiting to be saved that are longer than the place they are stored in, each as a validation
    /// problem naming its field; empty when everything fits. Asked before a save, so that a value that cannot fit is
    /// refused to its caller and not by the database.
    /// </summary>
    IReadOnlyList<BB.Domain.Error> Overflows();

    /// <summary>What waits at <paramref name="now"/>: due and failed timers, open jobs, tasks nobody holds, overdue tasks, open incidents, kept messages.</summary>
    Task<Backlog> BacklogAsync(DateTime now, CancellationToken cancellationToken);

    /// <summary>True when a save failed because someone else changed the same rows first.</summary>
    bool IsConflict(Exception exception);

    /// <summary>True when a save failed because someone else took the same unique value first.</summary>
    bool IsDuplicate(Exception exception);

    /// <summary>Forgets every unsaved change: a refused command leaves nothing behind.</summary>
    void Discard();
}

/// <summary>What one pass of the retention round deleted.</summary>
/// <param name="Cases">Cases deleted with their trees.</param>
/// <param name="CaseRows">Rows that hung on closed trees (history, tasks, jobs, timers, messages, incidents) deleted ahead of their cases.</param>
/// <param name="TechnicalRows">Applied requests, handled commands and sent events.</param>
/// <param name="Incidents">Resolved incidents.</param>
/// <param name="More">A bound of the pass was reached: another pass finds more.</param>
public sealed record RetentionSwept(int Cases, int CaseRows, int TechnicalRows, int Incidents, bool More)
{
    public int Total => Cases + CaseRows + TechnicalRows + Incidents;
}

/// <summary>The permission codes of the caller of the current request; empty outside a request.</summary>
public interface ICallerPermissions
{
    IReadOnlySet<string> Current { get; }
}

/// <summary>What became of a failed attempt of a timer.</summary>
public enum TimerPostponement
{
    /// <summary>The claim no longer holds the timer: nothing was written.</summary>
    NotHeld,

    /// <summary>The timer waits and is tried again.</summary>
    Postponed,

    /// <summary>This was the last allowed attempt: nothing was written, and the caller gives the timer up.</summary>
    LastAttempt,
}
