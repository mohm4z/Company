using System.Text.Json;
using BB.Application.Messaging;
using BB.Domain;
using BB.Application.Paging;
using Workflow.Application.Cases;
using Workflow.Application.Configuration;
using Workflow.Application.Models;
using Workflow.Application.Ports;
using Workflow.Contracts;
using Workflow.Contracts.Events;
using Workflow.Domain;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Definitions.Validation;
using Workflow.Domain.Engine;

namespace Workflow.Application.Features;

/// <summary>Import, read, validate and publish definitions.</summary>
public sealed class DefinitionService(IWorkflowStore store, CaseRunner runner, IOutbox outbox, WorkflowOptions options)
{
    public async Task<Result<IReadOnlyList<DefinitionFieldChange>>> DiffAsync(Guid id, Guid otherId, CancellationToken cancellationToken)
    {
        var from = await store.FindDefinitionAsync(id, cancellationToken);
        var to = await store.FindDefinitionAsync(otherId, cancellationToken);
        if (from is null || to is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        using var left = JsonDocument.Parse(from.Document);
        using var right = JsonDocument.Parse(to.Document);
        var fields = left.RootElement.EnumerateObject().Select(field => field.Name)
            .Union(right.RootElement.EnumerateObject().Select(field => field.Name), StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        var changes = new List<DefinitionFieldChange>();
        foreach (var field in fields)
        {
            var had = left.RootElement.TryGetProperty(field, out var before);
            var has = right.RootElement.TryGetProperty(field, out var after);
            if (!had || !has || !JsonElement.DeepEquals(before, after))
            {
                changes.Add(new DefinitionFieldChange(field, had ? before.Clone() : null, has ? after.Clone() : null));
            }
        }

        return Result.Success<IReadOnlyList<DefinitionFieldChange>>(changes);
    }

    public async Task<IReadOnlyList<DefinitionDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListDefinitionsAsync(cancellationToken)).Select(DefinitionDto.Of)];

    public async Task<Result<CursorPage<DefinitionDto>>> PageAsync(string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "definitions";
        if (!CatalogCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListDefinitionsAsync(cancellationToken, after, size + 1);
        return CatalogCursor.Page(rows.Select(DefinitionDto.Of).ToList(), size, d => new(view, d.Key, d.Scope, Version: d.Version));
    }

    public async Task<Result<DefinitionDetailDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var definition = await store.FindDefinitionAsync(id, cancellationToken);
        return definition is null ? WorkflowErrors.Definition.NotFound : await DetailAsync(definition, cancellationToken);
    }

    /// <summary>Stores a document as a new draft version of its key.</summary>
    public Task<Result<DefinitionDetailDto>> ImportAsync(string documentJson, string? scope, Guid? by, CancellationToken cancellationToken) =>
        ImportAsync(documentJson, scope, by, retry: true, cancellationToken);

    private async Task<Result<DefinitionDetailDto>> ImportAsync(string documentJson, string? scope, Guid? by, bool retry, CancellationToken cancellationToken)
    {
        var parsed = DefinitionParser.Parse(documentJson);
        if (!parsed.IsSuccess)
        {
            return Invalid(parsed.Findings);
        }

        scope ??= Definition.DefaultScope;
        if (scope != Definition.DefaultScope && !DefinitionFormats.IsScope(scope))
        {
            return WorkflowErrors.Definition.Invalid with { Field = "scope", Message = "The scope is not valid." };
        }

        var document = parsed.Document;
        var owner = await store.OwnerOfKeyAsync(document.Key, cancellationToken);
        if (owner is not null && owner != document.Owner)
        {
            return WorkflowErrors.Definition.OwnerMismatch;
        }

        // A key belongs to its owner from the first draft: a draft under the prefix of another owner would hold
        // that key against them, since the owner of a key is read from every version of it, drafts included.
        if (!document.Key.StartsWith(document.Owner + ".", StringComparison.Ordinal))
        {
            return Invalid([ValidationFinding.Error(
                ValidationCodes.WF001, DefinitionPath.Root.Property("key"), $"The key must start with the owner: '{document.Owner}.'.")]);
        }

        var newest = await store.FindNewestDefinitionAsync(document.Key, scope, cancellationToken);
        var hash = DefinitionHash.Of(document);
        var live = await store.FindLiveDefinitionAsync(document.Key, scope, cancellationToken);
        if (live?.DocumentHash == hash)
        {
            return await DetailAsync(live, cancellationToken);
        }

        if (newest is { Status: DefinitionStatus.Draft } && newest.DocumentHash == hash)
        {
            return await DetailAsync(newest, cancellationToken);
        }

        var definition = Definition.Draft(document, scope, (newest?.Version ?? 0) + 1, by, runner.Now);
        store.Add(definition);
        try
        {
            await runner.SaveAsync(cancellationToken);
        }
        catch (DefinitionConflictException)
        {
            store.Discard();
            if (retry) return await ImportAsync(documentJson, scope, by, retry: false, cancellationToken);
            return WorkflowErrors.Definition.PublishConflict;
        }
        return await DetailAsync(definition, cancellationToken);
    }

    public async Task<Result<DefinitionDetailDto>> SaveDraftAsync(Guid id, string json, long? version, CancellationToken ct)
    {
        var loaded = await LoadVersionAsync(id, version, ct);
        if (loaded.IsFailure)
        {
            return Result.Failure<DefinitionDetailDto>([.. loaded.Errors]);
        }

        var parsed = DefinitionParser.Parse(json);
        if (!parsed.IsSuccess)
        {
            return Invalid(parsed.Findings);
        }

        var updated = loaded.Value.ReplaceDraft(parsed.Document);
        if (updated.IsFailure)
        {
            return Result.Failure<DefinitionDetailDto>([.. updated.Errors]);
        }

        await runner.SaveAsync(ct);
        return await DetailAsync(loaded.Value, ct);
    }

    public async Task<Result<DefinitionDetailDto>> NewVersionAsync(Guid id, long? version, Guid? by, CancellationToken ct)
    {
        var loaded = await LoadVersionAsync(id, version, ct);
        if (loaded.IsFailure)
        {
            return Result.Failure<DefinitionDetailDto>([.. loaded.Errors]);
        }

        var source = loaded.Value;
        var newest = await store.FindNewestDefinitionAsync(source.Key, source.Scope, ct);
        var parsed = DefinitionParser.Parse(source.Document);
        if (!parsed.IsSuccess)
        {
            return Invalid(parsed.Findings);
        }

        var draft = Definition.Draft(parsed.Document, source.Scope, (newest?.Version ?? source.Version) + 1, by, runner.Now);
        store.Add(draft);
        try
        {
            await runner.SaveAsync(ct);
        }
        catch (DefinitionConflictException)
        {
            store.Discard();
            return WorkflowErrors.Definition.PublishConflict;
        }
        return await DetailAsync(draft, ct);
    }

    public async Task<Result> RemoveDraftAsync(Guid id, long? version, CancellationToken ct)
    {
        var loaded = await LoadVersionAsync(id, version, ct);
        if (loaded.IsFailure)
        {
            return loaded;
        }

        if (loaded.Value.Status != DefinitionStatus.Draft)
        {
            return Result.Failure(WorkflowErrors.Definition.NotDraft);
        }

        store.Remove(loaded.Value);
        await runner.SaveAsync(ct);
        return Result.Success();
    }

    public async Task<Result<DefinitionDto>> RetireAsync(Guid id, long? version, CancellationToken ct)
    {
        var loaded = await LoadVersionAsync(id, version, ct);
        if (loaded.IsFailure)
        {
            return Result.Failure<DefinitionDto>([.. loaded.Errors]);
        }

        var definition = loaded.Value;
        var now = runner.Now;
        var retired = definition.Retire(now);
        if (retired.IsFailure)
        {
            return Result.Failure<DefinitionDto>([.. retired.Errors]);
        }

        outbox.Enqueue(WorkflowTopics.Definitions, definition.Key, new DefinitionRetired(id, definition.Key, definition.Scope, definition.Version, now));
        await runner.SaveAsync(ct);
        return DefinitionDto.Of(definition);
    }

    private async Task<Result<Definition>> LoadVersionAsync(Guid id, long? version, CancellationToken ct)
    {
        var definition = await store.FindDefinitionAsync(id, ct);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        var check = Concurrency.Check(definition, version);
        return check.IsSuccess ? definition : Result.Failure<Definition>([.. check.Errors]);
    }

    /// <summary>Publishes a draft that passes every rule; the version that was live for the key is retired.</summary>
    public async Task<Result<DefinitionDto>> PublishAsync(Guid id, Guid? by, CancellationToken cancellationToken, ExpectedWorkflowVersion? expected = null)
    {
        var definition = await store.FindDefinitionAsync(id, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (definition.Status != DefinitionStatus.Draft)
        {
            return WorkflowErrors.Definition.NotDraft;
        }

        if (expected is not null && Concurrency.Check(definition, expected.Version) is { IsFailure: true } conflict)
        {
            return Result.Failure<DefinitionDto>([.. conflict.Errors]);
        }

        var errors = (await FindingsAsync(definition, cancellationToken)).Where(finding => finding.IsError).ToList();
        if (errors.Count > 0)
        {
            return Result.Failure<DefinitionDto>([.. Invalid(errors).Errors]);
        }

        var now = runner.Now;
        var live = await store.FindLiveDefinitionAsync(definition.Key, definition.Scope, cancellationToken);
        if (live is not null)
        {
            live.Retire(now);
            outbox.Enqueue(WorkflowTopics.Definitions, live.Key, new DefinitionRetired(live.Id, live.Key, live.Scope, live.Version, now));
        }
        definition.Publish(by, now);
        outbox.Enqueue(WorkflowTopics.Definitions, definition.Key, new DefinitionPublished(definition.Id, definition.Key, definition.Scope, definition.Version, now));
        try
        {
            await runner.SaveAsync(cancellationToken);
        }
        catch (DefinitionConflictException)
        {
            store.Discard();
            return WorkflowErrors.Definition.PublishConflict;
        }
        return DefinitionDto.Of(definition);
    }

    private async Task<DefinitionDetailDto> DetailAsync(Definition definition, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(definition.Document);
        var findings = await FindingsAsync(definition, cancellationToken);
        return new DefinitionDetailDto(
            DefinitionDto.Of(definition),
            document.RootElement.Clone(),
            [.. findings.Select(finding => new FindingDto(finding.Code, finding.Severity.ToString(), finding.Path, finding.Message))]);
    }

    private async Task<IReadOnlyList<ValidationFinding>> FindingsAsync(Definition definition, CancellationToken cancellationToken)
    {
        var parsed = DefinitionParser.Parse(definition.Document);
        if (!parsed.IsSuccess)
        {
            return parsed.Findings;
        }

        var catalog = new ValidationCatalog
        {
            Calendars = (await store.ListCalendarsAsync(cancellationToken)).Select(calendar => new CatalogCalendar(calendar.Owner, calendar.Code)).ToValueList(),
            Settings = (await store.ListSettingsAsync(cancellationToken))
                .Select(setting => new CatalogSetting(setting.Owner, setting.Key, setting.Scope, DataValue.Parse(setting.Value)))
                .ToValueList(),
            PublishedDefinitionKeys = (await store.PublishedKeysAsync(cancellationToken)).ToValueList(),
            MaxAutomaticSteps = options.Engine.MaxAutomaticSteps,
            ChainAnalysisBudget = options.Definitions.ChainAnalysisBudget,
            ChainWarningSteps = options.Definitions.ChainWarningSteps,
        };
        var findings = DefinitionValidator.Validate(parsed.Document, catalog).Findings.ToList();
        for (var index = 0; index < parsed.Document.Steps.Count; index++)
        {
            if (parsed.Document.Steps[index].Call is not { EffectiveVersion.Number: { } version } call)
            {
                continue;
            }

            var target = await store.FindDefinitionVersionAsync(call.Definition, definition.Scope, version, cancellationToken);
            if ((target is null || target.Status == DefinitionStatus.Draft) && definition.Scope != Definition.DefaultScope)
            {
                target = await store.FindDefinitionVersionAsync(call.Definition, Definition.DefaultScope, version, cancellationToken);
            }

            if (target is null || target.Status == DefinitionStatus.Draft)
            {
                findings.Add(ValidationFinding.Error(ValidationCodes.WF014, DefinitionPath.Root.Property("steps").Index(index).Property("call").Property("version"),
                    $"Version {version} of '{call.Definition}' has never been published at this scope."));
            }
        }

        return [.. findings, .. EngineSupport.Check(parsed.Document)];
    }

    private static Result<DefinitionDetailDto> Invalid(IEnumerable<ValidationFinding> findings) => Result.Failure<DefinitionDetailDto>(
        [.. findings.Select(finding => WorkflowErrors.Definition.Invalid with { Field = finding.Path, Message = $"{finding.Code}: {finding.Message}" })]);
}
