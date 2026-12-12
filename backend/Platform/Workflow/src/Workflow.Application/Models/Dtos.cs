using System.Text.Json;
using Workflow.Domain.Cases;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;

namespace Workflow.Application.Models;

public sealed record DefinitionDto(
    Guid Id,
    string Key,
    int Version,
    string Scope,
    string Owner,
    string Status,
    string NameEn,
    string NameAr,
    DateTime CreatedAtUtc,
    DateTime? PublishedAtUtc)
{
    public long RowVersion { get; init; }

    public static DefinitionDto Of(Definition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new(definition.Id, definition.Key, definition.Version, definition.Scope, definition.Owner, definition.Status.ToString(),
            definition.NameEn, definition.NameAr, definition.CreatedAt, definition.PublishedAt) { RowVersion = definition.RowVersion };
    }
}

/// <summary>A definition version with its document and what the validator says about it.</summary>
public sealed record DefinitionDetailDto(DefinitionDto Definition, JsonElement Document, IReadOnlyList<FindingDto> Findings);

public sealed record FindingDto(string Code, string Severity, string Path, string Message);

public sealed record FormChoiceDto(JsonElement Value, string LabelEn, string LabelAr);
public sealed record FormFieldDto(string Key, string LabelEn, string LabelAr, string Type, bool Required)
{
    public decimal? Min { get; init; }
    public decimal? Max { get; init; }
    public int? MaxLength { get; init; }
    public IReadOnlyList<FormChoiceDto> Options { get; init; } = [];
}

/// <summary>A manual transition the caller may take now.</summary>
public sealed record ActionDecisionDto(string Code, bool Available, string? Reason);

public sealed record ActionDto(
    string Code,
    string NameEn,
    string NameAr,
    bool RequiresComment,
    bool RequiresReason,
    string? ReasonList,
    IReadOnlyList<FormFieldDto> Form)
{
    public static ActionDto Of(Transition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        return new(
            transition.Code,
            transition.Name?.En ?? transition.Code,
            transition.Name?.Ar ?? transition.Code,
            transition.EffectiveRequiresComment,
            transition.EffectiveRequiresReason,
            transition.ReasonList,
            [.. (transition.Form ?? []).Select(field => new FormFieldDto(
                field.Key, field.Label.En, field.Label.Ar, DefinitionVocabulary.WordOf(field.Type), field.EffectiveRequired)
                {
                    Min = field.Min,
                    Max = field.Max,
                    MaxLength = field.MaxLength,
                    Options = [.. (field.Options ?? []).Select(option => new FormChoiceDto(
                        JsonSerializer.Deserialize<JsonElement>(option.Value.ToJson()), option.Label.En, option.Label.Ar))],
                })]);
    }
}

public sealed record TaskDto(
    Guid Id,
    Guid CaseId,
    string DefinitionKey,
    string Step,
    string TitleEn,
    string TitleAr,
    string Status,
    Guid? Assignee,
    string? QueueCode,
    DateTime? DueAtUtc,
    int Priority,
    DateTime CreatedAtUtc,
    string? Outcome,
    Guid? DelegatedBy,
    IReadOnlyList<ActionDto> Actions)
{
    public long Version { get; init; }

    public int StepVisit { get; init; }
    public IReadOnlyList<ActionDecisionDto> Decisions { get; init; } = [];

    public string? BusinessKey { get; init; }
    public string? CaseTitleEn { get; init; }
    public string? CaseTitleAr { get; init; }

    public static TaskDto Of(WorkTask task, IReadOnlyList<ActionDto>? actions = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        return new(task.Id, task.CaseId, task.DefinitionKey, task.Step, task.TitleEn, task.TitleAr, task.Status.ToString(), task.Assignee,
            task.QueueCode, task.DueAt, task.Priority, task.CreatedAt, task.Outcome, task.DelegatedBy, actions ?? []) { Version = task.Version, StepVisit = task.StepVisit };
    }
}

public sealed record CaseDto(
    Guid Id,
    string DefinitionKey,
    int DefinitionVersion,
    string? BusinessKey,
    string Scope,
    string Status,
    string Step,
    string? Outcome,
    int Priority,
    JsonElement Variables,
    Guid? StartedBy,
    DateTime StartedAtUtc,
    DateTime? ClosedAtUtc,
    IReadOnlyList<TaskDto> Tasks,
    IReadOnlyList<ActionDto> Actions,
    IReadOnlyList<TimerDto> Timers,
    Guid RootCaseId,
    Guid? ParentCaseId,
    string? BranchCode,
    IReadOnlyList<ChildCaseDto> Children,
    IReadOnlyList<IncidentDto> Incidents)
{
    public long Version { get; init; }

    public int StepVisit { get; init; }
    public IReadOnlyList<ActionDecisionDto> Decisions { get; init; } = [];
}

/// <summary>A case opened by a fork or a call step of this case, as far as this unit of work knows it.</summary>
public sealed record ChildCaseDto(Guid Id, string DefinitionKey, string? BranchCode, string Step, string Status);

/// <summary>A pending timer of a case: a timer transition of its step, or the due time of a task.</summary>
public sealed record TimerDto(Guid Id, string Kind, string Ref, DateTime DueAtUtc);

/// <summary>What became of a delivered message: Applied, Kept, Started or Duplicate, with the case it reached.</summary>
public sealed record DeliveryDto(string Outcome, Guid? CaseId)
{
    public const string Started = "Started";

    public const string Duplicate = "Duplicate";
}

public sealed record CaseSummaryDto(
    Guid Id,
    string DefinitionKey,
    string? BusinessKey,
    string Status,
    string Step,
    string? Outcome,
    DateTime StartedAtUtc,
    DateTime? ClosedAtUtc)
{
    public static CaseSummaryDto Of(WorkflowCase @case)
    {
        ArgumentNullException.ThrowIfNull(@case);
        return new(@case.Id, @case.DefinitionKey, @case.BusinessKey, @case.Status.ToString(), @case.Step, @case.Outcome, @case.StartedAt, @case.ClosedAt);
    }
}

/// <summary>The answer to a start: the case, and whether this call made it or found it already open.</summary>
public sealed record PersonAvailabilityDto(Guid Subject, string? DisplayName, bool Active, DateTime? AwayFrom, DateTime? AwayUntil, Guid? Deputy);

public sealed record StartedCaseDto(CaseDto Case, bool Created);

public sealed record DefinitionFieldChange(string Field, JsonElement? Before, JsonElement? After);

public sealed record HistoryDto(
    long Seq,
    string Kind,
    string? Transition,
    string? FromStep,
    string? ToStep,
    string? Trigger,
    Guid? ActorId,
    string? Client,
    Guid? TaskId,
    Guid? Subject,
    string? Comment,
    string? Reason,
    DateTime AtUtc)
{
    public static HistoryDto Of(HistoryEntry line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new(line.Seq, line.Kind.ToString(), line.Transition, line.FromStep, line.ToStep, line.TriggerKind, line.ActorId, line.Client,
            line.TaskId, line.Subject, line.CommentText, line.ReasonCode, line.At);
    }
}

/// <summary>A background round of the service and how often it is meant to run.</summary>
/// <summary>A queue of a published definition, with what waits in it and what is held.</summary>
public sealed record QueueDto(
    string DefinitionKey,
    string Scope,
    string Code,
    string NameEn,
    string NameAr,
    string Distribution,
    int? CapacityPerPerson,
    int Ready,
    int Held);

public sealed record OperationsStatusDto(DateTime SampledAtUtc, double TimerLagSeconds, double OutboxLagSeconds, long JobBacklog, long OpenIncidents);

public sealed record RoundDto(string Name, int EverySeconds, string Summary);

/// <summary>What one run of a background round handled.</summary>
public sealed record RoundRunDto(string Name, int Handled, string Outcome);

/// <summary>Something that stopped a case, a task, a job or a timer, and that a person has to look at.</summary>
public sealed record IncidentDto(
    Guid Id,
    Guid CaseId,
    string Kind,
    string? Cause,
    string Step,
    Guid? RefId,
    string? Details,
    int Occurrences,
    DateTime FirstSeenAtUtc,
    DateTime LastSeenAtUtc,
    string Status,
    string? Resolution,
    DateTime? ResolvedAtUtc,
    Guid? ResolvedBy)
{
    public static IncidentDto Of(Incident incident)
    {
        ArgumentNullException.ThrowIfNull(incident);
        return new(incident.Id, incident.CaseId, incident.Kind.ToString(), incident.Cause, incident.Step, incident.RefId, incident.Details, incident.Occurrences,
            incident.FirstSeenAt, incident.LastSeenAt, incident.Status.ToString(), incident.Resolution, incident.ResolvedAt, incident.ResolvedBy);
    }
}

/// <summary>A job as a worker takes it: what to do, which attempt it is, and the proof of the lease it holds.</summary>
public sealed record JobDto(
    Guid Id,
    Guid CaseId,
    string Step,
    string JobType,
    int Attempt,
    string Status,
    JsonElement Input,
    DateTime DeadlineAtUtc,
    Guid? LeaseToken,
    DateTime? LeaseUntilUtc)
{
    public static JobDto Of(WorkJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        using var input = JsonDocument.Parse(job.Input);
        return new(job.Id, job.CaseId, job.Step, job.JobType, job.Attempt, job.Status.ToString(), input.RootElement.Clone(), job.DeadlineAt, job.LeaseToken, job.LeaseUntil);
    }
}

/// <summary>The jobs one call took.</summary>
public sealed record JobBatchDto(IReadOnlyList<JobDto> Jobs);

/// <summary>How an attempt of a job failed, as its worker reports it.</summary>
public sealed record JobFailure(string ErrorCode, string? Message, bool Retry = false, int? Attempt = null, Guid? LeaseToken = null);
