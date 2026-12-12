using Workflow.Application.Models;
using Workflow.Domain.Administration;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Engine;
using Workflow.Domain.Directory;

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
    Task<OperationsStatusDto> OperationsStatusAsync(DateTime now, CancellationToken cancellationToken);

    void Add(Definition definition);

    void Remove(Definition definition);

    Task<Definition?> FindDefinitionAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The published version of a key at a scope.</summary>
    Task<Definition?> FindLiveDefinitionAsync(string key, string scope, CancellationToken cancellationToken);

    Task<Definition?> FindDefinitionVersionAsync(string key, string scope, int version, CancellationToken cancellationToken);

    /// <summary>The newest version of a key at a scope, whatever its status.</summary>
    Task<Definition?> FindNewestDefinitionAsync(string key, string scope, CancellationToken cancellationToken);

    /// <summary>The owner under which a key already exists, or null.</summary>
    Task<string?> OwnerOfKeyAsync(string key, CancellationToken cancellationToken);

    Task<IReadOnlyList<Definition>> ListDefinitionsAsync(CancellationToken cancellationToken, CatalogCursor? after = null, int? take = null);

    Task<IReadOnlyList<string>> PublishedKeysAsync(CancellationToken cancellationToken);

    /// <summary>A case with its open tasks and jobs, ready for the engine.</summary>
    Task<IReadOnlyList<string>> ClosedActorLedgersAsync(Guid rootId, CancellationToken cancellationToken);

    Task<CaseWork?> LoadCaseAsync(Guid caseId, CancellationToken cancellationToken);

    Task<Guid?> FindOpenCaseIdAsync(string openSlot, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfTaskAsync(Guid taskId, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfJobAsync(Guid jobId, CancellationToken cancellationToken);

    Task<bool> WasMoveRepairedAsync(Guid incidentId, CancellationToken cancellationToken);

    Task<Guid?> CaseIdOfIncidentAsync(Guid incidentId, CancellationToken cancellationToken);

    /// <summary>The incidents, the newest first: of one case or of all, the open ones or every one.</summary>
    Task<IReadOnlyList<Incident>> ListIncidentsAsync(Guid? caseId, bool openOnly, int take, CancellationToken cancellationToken, WorkCursor? after = null);

    /// <summary>
    /// A worker takes jobs of one type for a while: the ones that are offered, and the ones whose lease ran out.
    /// Of several workers that ask at the same moment, one gets each job.
    /// </summary>
    Task<IReadOnlyList<WorkJob>> ActivateJobsAsync(string jobType, string worker, DateTime now, DateTime until, int max, CancellationToken cancellationToken);

    /// <summary>The worker that holds the lease keeps the job longer. False when the lease is no longer its own.</summary>
    Task<bool> ExtendJobAsync(Guid jobId, Guid leaseToken, DateTime now, DateTime until, CancellationToken cancellationToken);

    /// <summary>Hands over what the engine made in one command: a new case, new tasks and jobs, history lines.</summary>
    void Track(CaseWork work, bool isNew);

    /// <summary>The messages kept for a business key that has no case yet, tracked: the case that opens takes them over.</summary>
    Task<IReadOnlyList<KeptMessage>> KeptForKeyAsync(string definitionKey, string scope, string businessKey, CancellationToken cancellationToken);

    void Add(KeptMessage message);

    void Add(AppliedRequest request);

    Task<AppliedRequest?> FindReceiptAsync(string key, CancellationToken cancellationToken);

    /// <summary>Whether a request of this key was applied before: a second delivery changes nothing.</summary>
    Task<bool> WasAppliedAsync(string requestKey, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the due timers for this round, each with one conditional update: of several pods that see the same row,
    /// one gets it. A lease that ran out is free again.
    /// </summary>
    Task<IReadOnlyList<(Guid TimerId, Guid CaseId)>> ClaimDueTimersAsync(string owner, DateTime now, DateTime until, int batch, CancellationToken cancellationToken);

    Task ReleaseTimerAsync(Guid timerId, string owner, DateTime now, CancellationToken cancellationToken);

    /// <summary>Counts a failed attempt: the timer waits longer each time and is given up after the last allowed one.</summary>


    /// <summary>The business keys that have kept messages and no case yet.</summary>
    Task<IReadOnlyList<KeptMessage>> DeferredMessagesAsync(int take, CancellationToken cancellationToken);

    /// <summary>The running roots that keep a message for one of their cases to take, the one that waits longest first, a page at a time.</summary>
    Task<IReadOnlyList<Guid>> RootsWithKeptMessagesAsync(DateTime now, int skip, int take, CancellationToken cancellationToken);

    Task<IReadOnlyList<(string DefinitionKey, string Scope, string BusinessKey)>> KeysWithKeptMessagesAsync(int take, CancellationToken cancellationToken);

    Task<int> DeleteExpiredMessagesAsync(DateTime now, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkflowCase>> ListCasesAsync(Guid? startedBy, int take, CancellationToken cancellationToken, WorkCursor? after = null);

    /// <summary>
    /// The root cases a person may read without a rule that needs the case itself: the ones they started, the ones
    /// with a task they hold, may take or did anywhere in the tree, and the ones of these definitions.
    /// </summary>
    Task<bool> CompletedWorkInTreeAsync(Guid root, Guid subject, CancellationToken cancellationToken);

    Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid caseId, long after, int take, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkTask>> TasksOfCaseAsync(Guid caseId, CancellationToken cancellationToken);

    Task<IReadOnlyList<WorkTask>> ListTasksAsync(TaskView view, Actor actor, int take, CancellationToken cancellationToken, WorkCursor? after = null);

    void Add(MigrationPlan plan);

    void Add(MigrationRefusal refusal);

    /// <summary>A migration plan, tracked.</summary>
    Task<MigrationPlan?> FindMigrationAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The migration plans, the newest first.</summary>
    Task<IReadOnlyList<MigrationPlan>> ListMigrationsAsync(int take, CancellationToken cancellationToken, WorkCursor? after = null);

    Task<IReadOnlyList<MigrationRefusal>> ListMigrationRefusalsAsync(Guid planId, int take, CancellationToken cancellationToken);

    /// <summary>The plans the migration round works on.</summary>
    Task<IReadOnlyList<Guid>> RunningMigrationsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The roots of the trees that have an open case on a version of a definition; with a plan, without the trees
    /// that plan refused.
    /// </summary>
    Task<IReadOnlyList<Guid>> TreesToMoveAsync(Guid fromDefinitionId, Guid? planId, int take, CancellationToken cancellationToken);

    /// <summary>What each person has of one queue: the tasks they hold, and when one of its tasks was last given to them.</summary>
    Task<IReadOnlyDictionary<string, QueueDeclaration>> QueuePoliciesAsync(string definitionKey, string scope, IReadOnlyCollection<string> queues, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, QueueLoad>> QueueLoadsAsync(string definitionKey, string scope, string queueCode, CancellationToken cancellationToken);

    /// <summary>The tasks of push queues that have nobody yet, in running cases: the most urgent first.</summary>
    Task<IReadOnlyList<(Guid TaskId, Guid CaseId)>> TasksAwaitingAllocationAsync(int take, CancellationToken cancellationToken);

    /// <summary>The open tasks, the most urgent first: every one, or those of one definition, or of one of its queues.</summary>
    Task<IReadOnlyList<WorkTask>> ListOpenTasksAsync(string? definitionKey, string? queueCode, int take, CancellationToken cancellationToken, WorkCursor? after = null);

    /// <summary>How many tasks wait in each queue and how many are held, by definition key and queue code.</summary>
    Task<IReadOnlyList<(string DefinitionKey, string Scope, string QueueCode, int Ready, int Held)>> QueueCountsAsync(CancellationToken cancellationToken);

    /// <summary>The groups (`source:CODE`) of a person.</summary>
    Task<IReadOnlySet<string>> GroupsOfAsync(Guid subject, CancellationToken cancellationToken);

    Task<IReadOnlyList<ManagerLink>> ManagersOfAsync(IReadOnlyCollection<Guid> subjects, CancellationToken cancellationToken);

    /// <summary>Replaces what one client system says about a person.</summary>
    Task<IReadOnlyDictionary<Guid, DateTime>> AbsentPeopleAsync(DateTime now, CancellationToken cancellationToken);

    Task<IReadOnlyList<(Guid Task, Guid Case, Guid Holder)>> AbsentTasksAsync(DateTime now, int offset, int take, CancellationToken cancellationToken);

    Task<T> WithRootLockAsync<T>(Guid caseId, int waitSeconds, Func<Task<T>> operation, CancellationToken cancellationToken);

    Task<bool> WithPersonLockAsync(Guid subject, Func<Task<bool>> operation, CancellationToken cancellationToken);

    Task<Person?> FindPersonAsync(Guid subject, CancellationToken cancellationToken);

    Task ReplacePersonAsync(PersonRecord person, DateTime now, CancellationToken cancellationToken);

    /// <summary>Every setting; the table is small and the services choose from it.</summary>
    Task<IReadOnlyList<Setting>> ListSettingsAsync(CancellationToken cancellationToken, string? owner = null, CatalogCursor? after = null, int? take = null);

    /// <summary>One setting, tracked.</summary>
    Task<Setting?> FindSettingAsync(string owner, string key, string scope, CancellationToken cancellationToken);

    void Add(Setting setting);

    void Remove(Setting setting);

    Task<IReadOnlyList<CalendarRecord>> ListCalendarsAsync(CancellationToken cancellationToken, CatalogCursor? after = null, int? take = null);

    /// <summary>One calendar, tracked.</summary>
    Task<CalendarRecord?> FindCalendarAsync(string owner, string code, CancellationToken cancellationToken);

    void Add(CalendarRecord calendar);

    /// <summary>The active people of each of these groups (`source:CODE`).</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<Guid>>> MembersOfAsync(IReadOnlyCollection<string> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes what is no longer kept, a bounded part for each call: the closed trees that closed before
    /// <paramref name="historyBefore"/> with everything of theirs, the technical rows (applied requests, handled
    /// commands, sent events) older than <paramref name="technicalBefore"/>, and the incidents resolved before
    /// <paramref name="incidentsBefore"/>.
    /// </summary>
    Task<RetentionSwept> DeleteExpiredAsync(DateTime historyBefore, DateTime technicalBefore, DateTime incidentsBefore, int trees, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Raises <see cref="ValueTooLongException"/> when a text waiting to be saved is longer than its column. A command
    /// asks before it publishes or saves, also when the save itself is left to its caller.
    /// </summary>
    void EnsureFits();

    /// <summary>Forgets every unsaved change: a refused command leaves nothing behind.</summary>
    void Discard();
}

/// <summary>What one pass of the retention round deleted.</summary>
public sealed record RetentionSwept(int Cases, int TechnicalRows, int Incidents)
{
    public int Total => Cases + TechnicalRows + Incidents;
}

/// <summary>The permission codes of the caller of the current request; empty outside a request.</summary>
public interface ICallerPermissions
{
    IReadOnlySet<string> Current { get; }

    IReadOnlySet<string> ForSubject(Guid subject) => System.Collections.Frozen.FrozenSet<string>.Empty;
}
