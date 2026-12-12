using BB.Domain;
using Workflow.Domain.Data;
using Workflow.Domain.Errors;

namespace Workflow.Domain;

/// <summary>
/// Every error the service answers with (docs/plans/WORKFLOW-PLAN.md §6.1), each once, grouped by area, built from the
/// Workflow catalog (<see cref="WorkflowErrorCodes"/>, owner <c>WFL</c>; docs/plans/ERROR-HANDLING-PLAN.md E4). The code on
/// the wire is the catalog's numbered code (<c>BUS-WFL-0001</c>), and its kind makes <c>ToProblem()</c> answer the status
/// of the table: 400 for a validation error, 403 for the four "not permitted" errors (kind <c>Forbidden</c>), 404 for one
/// that is not found, 409 for a conflict. A message is short, in English, and never holds data of a case; a site may give
/// a more precise English message or another field, never another code.
/// </summary>
public static class WorkflowErrors
{
    /// <summary>Every error of this class, in the sequence of the table.</summary>
    public static ValueList<Error> All { get; } =
    [
        Action.InputsInvalid, Case.VariablesInvalid, Case.BusinessKeyRequired, Definition.Invalid, Message.PayloadInvalid,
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
        Action.StepVisitRequired, Person.GroupsInvalid, Calendar.Invalid, Setting.NotFound, Setting.Invalid,
        Round.NotFound, Command.TooLarge, Command.KeyReused, Page.ListInvalid, Page.HistoryInvalid,
    ];

    /// <summary>Taking a transition: a task action or a case action.</summary>
    public static class Action
    {
        public static readonly Error InputsInvalid = WorkflowErrorCodes.Action.InputsInvalid.ToError();

        /// <summary>The action needs the step visit the screen loaded (the case's own concurrency token) and got none.</summary>
        public static readonly Error StepVisitRequired = WorkflowErrorCodes.Action.StepVisit.Required.ToError();
        public static readonly Error NotPermitted = WorkflowErrorCodes.Action.NotPermitted.ToError();
        public static readonly Error StepMoved = WorkflowErrorCodes.Action.StepMoved.ToError();
        public static readonly Error NotOffered = WorkflowErrorCodes.Action.NotOffered.ToError();
        public static readonly Error ConditionFalse = WorkflowErrorCodes.Action.ConditionFalse.ToError();
        public static readonly Error DataError = WorkflowErrorCodes.Action.DataError.ToError();
        public static readonly Error TaskRequired = WorkflowErrorCodes.Action.TaskRequired.ToError();
    }

    /// <summary>A case and its life.</summary>
    public static class Case
    {
        public static readonly Error VariablesInvalid = WorkflowErrorCodes.Case.VariablesInvalid.ToError();
        public static readonly Error BusinessKeyRequired = WorkflowErrorCodes.Case.BusinessKeyRequired.ToError();
        public static readonly Error StartNotPermitted = WorkflowErrorCodes.Case.StartNotPermitted.ToError();
        public static readonly Error NotFound = WorkflowErrorCodes.Case.NotFound.ToError();
        public static readonly Error Closed = WorkflowErrorCodes.Case.Closed.ToError();
        public static readonly Error Suspended = WorkflowErrorCodes.Case.Suspended.ToError();
        public static readonly Error NotSuspended = WorkflowErrorCodes.Case.NotSuspended.ToError();
        public static readonly Error Faulted = WorkflowErrorCodes.Case.Faulted.ToError();
        public static readonly Error NotRoot = WorkflowErrorCodes.Case.NotRoot.ToError();
        public static readonly Error StarterRequired = WorkflowErrorCodes.Case.StarterRequired.ToError();
    }

    /// <summary>A human task.</summary>
    public static class Task
    {
        public static readonly Error NotCandidate = WorkflowErrorCodes.Task.NotCandidate.ToError();
        public static readonly Error NotHolder = WorkflowErrorCodes.Task.NotHolder.ToError();
        public static readonly Error NotFound = WorkflowErrorCodes.Task.NotFound.ToError();
        public static readonly Error ClaimedByOther = WorkflowErrorCodes.Task.ClaimedByOther.ToError();
        public static readonly Error CapacityReached = WorkflowErrorCodes.Task.CapacityReached.ToError();
        public static readonly Error Closed = WorkflowErrorCodes.Task.Closed.ToError();
    }

    /// <summary>A definition and its versions.</summary>
    public static class Definition
    {
        public static readonly Error Invalid = WorkflowErrorCodes.Definition.Invalid.ToError();
        public static readonly Error NotFound = WorkflowErrorCodes.Definition.NotFound.ToError();
        public static readonly Error NotDraft = WorkflowErrorCodes.Definition.NotDraft.ToError();
        public static readonly Error NotPublished = WorkflowErrorCodes.Definition.NotPublished.ToError();
        public static readonly Error PublishConflict = WorkflowErrorCodes.Definition.PublishConflict.ToError();
        public static readonly Error OwnerMismatch = WorkflowErrorCodes.Definition.OwnerMismatch.ToError();
    }

    /// <summary>A message delivered to a case.</summary>
    public static class Message
    {
        public static readonly Error PayloadInvalid = WorkflowErrorCodes.Message.PayloadInvalid.ToError();
        public static readonly Error Unknown = WorkflowErrorCodes.Message.Unknown.ToError();
        public static readonly Error NotAwaited = WorkflowErrorCodes.Message.NotAwaited.ToError();
    }

    /// <summary>A job a client system performs.</summary>
    public static class Job
    {
        public static readonly Error ResultInvalid = WorkflowErrorCodes.Job.ResultInvalid.ToError();
        public static readonly Error NotFound = WorkflowErrorCodes.Job.NotFound.ToError();
        public static readonly Error LeaseLost = WorkflowErrorCodes.Job.LeaseLost.ToError();
        public static readonly Error StaleAttempt = WorkflowErrorCodes.Job.StaleAttempt.ToError();
    }

    /// <summary>An incident an operator resolves.</summary>
    public static class Incident
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Incident.NotFound.ToError();
        public static readonly Error StillFailing = WorkflowErrorCodes.Incident.StillFailing.ToError();
    }

    /// <summary>A migration plan.</summary>
    public static class Migration
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Migration.NotFound.ToError();
        public static readonly Error AlreadyRunning = WorkflowErrorCodes.Migration.AlreadyRunning.ToError();
        public static readonly Error Invalid = WorkflowErrorCodes.Migration.Invalid.ToError();
        public static readonly Error Closed = WorkflowErrorCodes.Migration.Closed.ToError();
        public static readonly Error NotMovable = WorkflowErrorCodes.Migration.NotMovable.ToError();
    }

    /// <summary>A person of the directory.</summary>
    public static class Person
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Person.NotFound.ToError();
        public static readonly Error GroupsInvalid = WorkflowErrorCodes.Person.Groups.Invalid.ToError();
    }

    /// <summary>A business calendar.</summary>
    public static class Calendar
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Calendar.NotFound.ToError();
        public static readonly Error Invalid = WorkflowErrorCodes.Calendar.Invalid.ToError();
    }

    /// <summary>A setting the definitions read by key.</summary>
    public static class Setting
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Setting.NotFound.ToError();
        public static readonly Error Invalid = WorkflowErrorCodes.Setting.Invalid.ToError();
    }

    /// <summary>A queue of a definition.</summary>
    public static class Queue
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Queue.NotFound.ToError();
    }

    /// <summary>The client system behind a Kafka command; these two are never answered over HTTP.</summary>
    public static class Client
    {
        public static readonly Error Unknown = WorkflowErrorCodes.Client.Unknown.ToError();
        public static readonly Error NotOwner = WorkflowErrorCodes.Client.NotOwner.ToError();
    }

    /// <summary>A Kafka command of a client system (protocol, not business).</summary>
    public static class Command
    {
        public static readonly Error TooLarge = WorkflowErrorCodes.Command.TooLarge.ToError();
        public static readonly Error KeyReused = WorkflowErrorCodes.Command.KeyReused.ToError();
    }

    /// <summary>A page of a list or of a case's history.</summary>
    public static class Page
    {
        /// <summary>The smallest and largest page size of every list.</summary>
        public const int MinSize = 1;
        public const int MaxSize = 200;

        public static readonly Error ListInvalid = WorkflowErrorCodes.List.Page.Invalid.ToError(("min", MinSize), ("max", MaxSize));
        public static readonly Error HistoryInvalid = WorkflowErrorCodes.History.Page.Invalid.ToError(("min", MinSize), ("max", MaxSize));
    }

    /// <summary>The background rounds of the service.</summary>
    public static class Round
    {
        public static readonly Error NotFound = WorkflowErrorCodes.Round.NotFound.ToError();
    }
}
