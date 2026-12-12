using System.Collections.Frozen;
using BB.Domain;
using Workflow.Domain.Data;

namespace Workflow.Domain;

/// <summary>
/// Every error the service answers with (docs/WORKFLOW-PLAN.md §6.1), each once, grouped by area. The code on the wire
/// is <c>Workflow.&lt;Area&gt;.&lt;Name&gt;</c>, and the kind of each error makes <c>ToProblem()</c> answer the status
/// of the table: 400 for a validation error, 404 for one that is not found, 409 for a conflict. The four errors of the
/// 403 row are conflicts by kind — the building blocks have no kind for 403 — and the Api answers 403 when the first
/// error's code is in <see cref="Forbidden"/>. A message is short, in English, and never holds data of a case.
/// </summary>
public static class WorkflowErrors
{
    /// <summary>The errors that are answered 403, by code.</summary>
    public static IReadOnlySet<string> Forbidden { get; } = FrozenSet.ToFrozenSet(
        [Action.NotPermitted.Code, Task.NotCandidate.Code, Task.NotHolder.Code, Case.StartNotPermitted.Code],
        StringComparer.Ordinal);

    /// <summary>Every error of this class, in the sequence of the table.</summary>
    public static ValueList<Error> All { get; } =
    [
        Action.InputsInvalid, Action.StepVisitRequired, Case.VariablesInvalid, Case.BusinessKeyRequired, Definition.Invalid, Message.PayloadInvalid,
        Message.Unknown, Job.ResultInvalid, Migration.Invalid,
        Action.NotPermitted, Task.NotCandidate, Task.NotHolder, Case.StartNotPermitted,
        Case.NotFound, Task.NotFound, Definition.NotFound, Job.NotFound, Incident.NotFound, Migration.NotFound,
        Person.NotFound, Calendar.NotFound, Queue.NotFound,
        Action.StepMoved, Action.NotOffered, Action.ConditionFalse, Action.DataError, Action.TaskRequired,
        Case.Closed, Case.Suspended, Case.NotSuspended, Case.Faulted, Case.NotRoot, Case.StarterRequired,
        Task.ClaimedByOther, Task.CapacityReached, Task.Closed,
        Definition.NotDraft, Definition.NotPublished, Definition.PublishConflict, Definition.OwnerMismatch,
        Job.LeaseLost, Job.StaleAttempt, Message.NotAwaited, Incident.StillFailing, Migration.AlreadyRunning,
        Migration.Closed, Migration.NotMovable,
        Client.Unknown, Client.NotOwner,
    ];

    /// <summary>True when <paramref name="error"/> is one of the 403 row.</summary>
    public static bool IsForbidden(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Forbidden.Contains(error.Code);
    }

    /// <summary>Taking a transition: a task action or a case action.</summary>
    public static class Action
    {
        public static readonly Error InputsInvalid = Error.Validation("Workflow.Action.InputsInvalid", "The inputs of the action are not valid.");
        public static readonly Error StepVisitRequired = Error.Validation("Workflow.Action.StepVisitRequired", "A case action names the step visit it was offered at.", "stepVisit");
        public static readonly Error NotPermitted = Error.Conflict("Workflow.Action.NotPermitted", "The caller may not take this action.");
        public static readonly Error StepMoved = Error.Conflict("Workflow.Action.StepMoved", "The case has left the step the action belongs to.");
        public static readonly Error NotOffered = Error.Conflict("Workflow.Action.NotOffered", "The action is not offered at the current step.");
        public static readonly Error ConditionFalse = Error.Conflict("Workflow.Action.ConditionFalse", "The condition of the action does not hold.");
        public static readonly Error DataError = Error.Conflict("Workflow.Action.DataError", "The action met a data error; an incident is open on the case.");
        public static readonly Error TaskRequired = Error.Conflict("Workflow.Action.TaskRequired", "The action is taken by completing a task.");
    }

    /// <summary>A case and its life.</summary>
    public static class Case
    {
        public static readonly Error VariablesInvalid = Error.Validation("Workflow.Case.VariablesInvalid", "The variables are not valid.");
        public static readonly Error BusinessKeyRequired = Error.Validation("Workflow.Case.BusinessKeyRequired", "A business key is required.");
        public static readonly Error StartNotPermitted = Error.Conflict("Workflow.Case.StartNotPermitted", "The caller may not start a case of this definition.");
        public static readonly Error AlreadyOpen = Error.Conflict("Workflow.Case.AlreadyOpen", "A case is already open for this business key.");
        public static readonly Error NotFound = Error.NotFound("Workflow.Case.NotFound", "The case was not found.");
        public static readonly Error Closed = Error.Conflict("Workflow.Case.Closed", "The case is closed.");
        public static readonly Error Suspended = Error.Conflict("Workflow.Case.Suspended", "The case is suspended.");
        public static readonly Error NotSuspended = Error.Conflict("Workflow.Case.NotSuspended", "The case is not suspended.");
        public static readonly Error Faulted = Error.Conflict("Workflow.Case.Faulted", "The case is faulted; an incident is open on it.");
        public static readonly Error NotRoot = Error.Conflict("Workflow.Case.NotRoot", "The command applies to a root case only.");
        public static readonly Error StarterRequired = Error.Conflict("Workflow.Case.StarterRequired", "The definition needs a person as the starter of the case.");
    }

    /// <summary>A human task.</summary>
    public static class Task
    {
        public static readonly Error NotCandidate = Error.Conflict("Workflow.Task.NotCandidate", "The caller is not a candidate of the task.");
        public static readonly Error NotHolder = Error.Conflict("Workflow.Task.NotHolder", "The caller does not hold the task.");
        public static readonly Error NotFound = Error.NotFound("Workflow.Task.NotFound", "The task was not found.");
        public static readonly Error ClaimedByOther = Error.Conflict("Workflow.Task.ClaimedByOther", "Another person holds the task.");
        public static readonly Error CapacityReached = Error.Conflict("Workflow.Task.CapacityReached", "The person holds as many tasks of the queue as its capacity allows.");
        public static readonly Error Closed = Error.Conflict("Workflow.Task.Closed", "The task is closed.");
        public static readonly Error OneVoteEach = Error.Conflict("Workflow.Task.OneVoteEach", "The person has a vote of their own at this step: one vote each.");
    }

    /// <summary>A definition and its versions.</summary>
    public static class Definition
    {
        public static readonly Error Invalid = Error.Validation("Workflow.Definition.Invalid", "The definition is not valid.");
        public static readonly Error NotFound = Error.NotFound("Workflow.Definition.NotFound", "The definition was not found.");
        public static readonly Error NotDraft = Error.Conflict("Workflow.Definition.NotDraft", "The definition version is not a draft.");
        public static readonly Error NotPublished = Error.Conflict("Workflow.Definition.NotPublished", "The definition version is not published.");
        public static readonly Error PublishConflict = Error.Conflict("Workflow.Definition.PublishConflict", "Another version of the definition was published at the same time.");
        public static readonly Error OwnerMismatch = Error.Conflict("Workflow.Definition.OwnerMismatch", "The definition key exists under another owner.");
    }

    /// <summary>A message delivered to a case.</summary>
    public static class Message
    {
        public static readonly Error PayloadInvalid = Error.Validation("Workflow.Message.PayloadInvalid", "The payload of the message is not valid.");
        public static readonly Error Unknown = Error.Validation("Workflow.Message.Unknown", "No definition concerned declares a message of this name.");
        public static readonly Error NotAwaited = Error.Conflict("Workflow.Message.NotAwaited", "No step waits for the message.");
    }

    /// <summary>A job a client system performs.</summary>
    public static class Job
    {
        public static readonly Error ResultInvalid = Error.Validation("Workflow.Job.ResultInvalid", "The result of the job is not valid.");
        public static readonly Error NotFound = Error.NotFound("Workflow.Job.NotFound", "The job was not found.");
        public static readonly Error LeaseLost = Error.Conflict("Workflow.Job.LeaseLost", "The lease of the job is lost.");
        public static readonly Error StaleAttempt = Error.Conflict("Workflow.Job.StaleAttempt", "The outcome belongs to an earlier attempt of the job.");
    }

    /// <summary>An incident an operator resolves.</summary>
    public static class Incident
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Incident.NotFound", "The incident was not found.");
        public static readonly Error StillFailing = Error.Conflict("Workflow.Incident.StillFailing", "The cause of the incident is still there.");
    }

    /// <summary>A migration plan.</summary>
    public static class Migration
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Migration.NotFound", "The migration plan was not found.");
        public static readonly Error AlreadyRunning = Error.Conflict("Workflow.Migration.AlreadyRunning", "The migration plan is already running.");
        public static readonly Error Invalid = Error.Validation("Workflow.Migration.Invalid", "The migration plan is not valid.");
        public static readonly Error Closed = Error.Conflict("Workflow.Migration.Closed", "The migration plan is finished.");
        public static readonly Error NotMovable = Error.Conflict("Workflow.Migration.NotMovable", "The case cannot move to the other version as it stands.");
    }

    /// <summary>A person of the directory.</summary>
    public static class Person
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Person.NotFound", "The person was not found.");
    }

    /// <summary>A business calendar.</summary>
    public static class Calendar
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Calendar.NotFound", "The calendar was not found.");
        public static readonly Error Invalid = Error.Validation("Workflow.Calendar.Invalid", "The calendar is not valid.");
    }

    /// <summary>A setting the definitions read by key.</summary>
    public static class Setting
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Setting.NotFound", "The setting was not found.");
        public static readonly Error Invalid = Error.Validation("Workflow.Setting.Invalid", "The setting is not valid.");
    }

    /// <summary>A queue of a definition.</summary>
    public static class Queue
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Queue.NotFound", "The queue was not found.");
    }

    /// <summary>The client system behind a Kafka command; these two are never answered over HTTP.</summary>
    public static class Client
    {
        public static readonly Error Unknown = Error.Validation("Workflow.Client.Unknown", "The client system of the command is not registered.");
        public static readonly Error NotOwner = Error.Conflict("Workflow.Client.NotOwner", "The client system does not own what the command names.");
        public static readonly Error CommandIdRequired = Error.Validation("Workflow.Client.CommandIdRequired", "A command carries its own CommandId.");
    }

    /// <summary>The background rounds of the service.</summary>
    public static class Value
    {
        /// <summary>A text is longer than the place it is stored in: nothing of the command is kept.</summary>
        public static Error TooLong(string field, int length, int limit) =>
            Error.Validation("Workflow.Value.TooLong", $"The value of '{field}' has {length} characters; at most {limit} fit.", field);
    }

    public static class Round
    {
        public static readonly Error NotFound = Error.NotFound("Workflow.Round.NotFound", "No background round has this name.");
    }
}
