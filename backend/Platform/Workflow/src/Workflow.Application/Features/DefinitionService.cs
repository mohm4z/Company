using System.Text.Json;
using BB.Application.Messaging;
using BB.Domain;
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
    public async Task<IReadOnlyList<DefinitionDto>> ListAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListDefinitionsAsync(cancellationToken)).Select(DefinitionDto.Of)];

    public async Task<Result<DefinitionDetailDto>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var definition = await store.FindDefinitionAsync(id, cancellationToken);
        return definition is null ? WorkflowErrors.Definition.NotFound : await DetailAsync(definition, cancellationToken);
    }

    /// <summary>
    /// Stores a document as a new draft version of its key. A document that breaks a rule of the validator is kept
    /// too, with its findings: it is the publication that refuses it. An unchanged document creates no version.
    /// </summary>
    public async Task<Result<DefinitionDetailDto>> ImportAsync(string documentJson, string? scope, Guid? by, CancellationToken cancellationToken)
    {
        // Before the text is read: a document has a size the service agrees to parse, keep and compile.
        if (documentJson is not null && System.Text.Encoding.UTF8.GetByteCount(documentJson) > options.Engine.MaxDefinitionBytes)
        {
            return WorkflowErrors.Definition.Invalid with { Message = $"The document is larger than {options.Engine.MaxDefinitionBytes} bytes." };
        }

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

        // A key belongs to its owner: a document that names another's is refused here, before it becomes a version.
        if (!document.Key.StartsWith(document.Owner + ".", StringComparison.Ordinal))
        {
            return Invalid([ValidationFinding.Error(
                ValidationCodes.WF001, DefinitionPath.Root.Property("key"), $"The key must start with the owner: '{document.Owner}.'.")]);
        }

        // An unchanged document creates no version: the pipeline of a system imports on every run. The live version
        // is answered when the document is the live one, and so is a draft that waits with this very document.
        var hash = DefinitionHash.Of(document);
        var live = await store.FindLiveDefinitionAsync(document.Key, scope, cancellationToken);
        if (live is not null && live.DocumentHash == hash)
        {
            return await DetailAsync(live, cancellationToken);
        }

        var newest = await store.FindNewestDefinitionAsync(document.Key, scope, cancellationToken);
        if (newest is { Status: DefinitionStatus.Draft } && newest.DocumentHash == hash)
        {
            return await DetailAsync(newest, cancellationToken);
        }

        var definition = Definition.Draft(document, scope, (newest?.Version ?? 0) + 1, by, runner.Now);
        store.Add(definition);
        await runner.SaveAsync(cancellationToken);
        return await DetailAsync(definition, cancellationToken);
    }

    /// <summary>
    /// Publishes a draft that passes every rule; the version that was live for the key is retired. With
    /// <paramref name="expectedVersion"/> (the <c>rowVersion</c> the caller read) a draft that changed since is refused.
    /// </summary>
    public async Task<Result<DefinitionDto>> PublishAsync(Guid id, Guid? by, CancellationToken cancellationToken, long? expectedVersion = null)
    {
        var definition = await store.FindDefinitionAsync(id, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (expectedVersion is { } expected && expected != definition.RowVersion)
        {
            return Concurrency.Conflict;
        }

        if (definition.Status != DefinitionStatus.Draft)
        {
            return WorkflowErrors.Definition.NotDraft;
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
            // The version that gives way is retired in this transaction, and says so like any other retirement.
            live.Retire(now);
            outbox.Enqueue(WorkflowTopics.Definitions, live.Key, new DefinitionRetired(live.Id, live.Key, live.Scope, live.Version, now));
        }

        definition.Publish(by, now);
        outbox.Enqueue(WorkflowTopics.Definitions, definition.Key, new DefinitionPublished(definition.Id, definition.Key, definition.Scope, definition.Version, now));
        try
        {
            await runner.SaveAsync(cancellationToken);
        }
        catch (Exception exception) when (store.IsConflict(exception) || store.IsDuplicate(exception))
        {
            // Two publications of one key and scope: the row version of the retired version, or the one live slot,
            // lets one of them through. The other changed nothing.
            store.Discard();
            return WorkflowErrors.Definition.PublishConflict;
        }

        return DefinitionDto.Of(definition);
    }

    /// <summary>
    /// Takes a published version out of use: no new case starts on it, and the cases that run on it keep it. Its key
    /// has no live version at that scope until another is published.
    /// </summary>
    public async Task<Result<DefinitionDto>> RetireAsync(Guid id, CancellationToken cancellationToken, long? expectedVersion = null)
    {
        var definition = await store.FindDefinitionAsync(id, cancellationToken);
        if (definition is null)
        {
            return WorkflowErrors.Definition.NotFound;
        }

        if (expectedVersion is { } expected && expected != definition.RowVersion)
        {
            return Concurrency.Conflict;
        }

        if (definition.Status != DefinitionStatus.Published)
        {
            return WorkflowErrors.Definition.NotPublished;
        }

        var now = runner.Now;
        definition.Retire(now);
        outbox.Enqueue(WorkflowTopics.Definitions, definition.Key, new DefinitionRetired(definition.Id, definition.Key, definition.Scope, definition.Version, now));
        await runner.SaveAsync(cancellationToken);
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

        // What the definitions this one calls keep sensitive: a value keeps its secrecy across a call.
        var sensitive = new List<CatalogSensitive>();
        foreach (var call in parsed.Document.Steps.Select(step => step.Call).OfType<CallBlock>().DistinctBy(call => (call.Definition, call.EffectiveVersion.Number)))
        {
            var called = call.EffectiveVersion.Number is { } number
                ? await store.FindDefinitionVersionAsync(call.Definition, definition.Scope, number, cancellationToken)
                    ?? await store.FindDefinitionVersionAsync(call.Definition, Definition.DefaultScope, number, cancellationToken)
                : await store.FindLiveDefinitionAsync(call.Definition, definition.Scope, cancellationToken)
                    ?? await store.FindLiveDefinitionAsync(call.Definition, Definition.DefaultScope, cancellationToken);
            if (called is not null && DefinitionParser.Parse(called.Document) is { IsSuccess: true, Document: { } other })
            {
                sensitive.AddRange(other.Variables.OrEmpty()
                    .Where(variable => variable.Value.EffectiveSensitive)
                    .Select(variable => new CatalogSensitive(call.Definition, variable.Key)));
            }
        }

        // A call that names a version by number names one a case can enter: published or retired. This version itself
        // counts, for a definition that calls its own key.
        var versions = new List<CatalogVersion> { new(definition.Key, definition.Version) };
        foreach (var (key, number) in parsed.Document.Steps
            .Select(step => step.Call).OfType<CallBlock>()
            .Where(call => call.EffectiveVersion.Number is not null)
            .Select(call => (call.Definition, call.EffectiveVersion.Number!.Value))
            .Distinct())
        {
            if (await store.HasUsableVersionAsync(key, number, cancellationToken))
            {
                versions.Add(new CatalogVersion(key, number));
            }
        }

        var catalog = new ValidationCatalog
        {
            SensitiveVariables = sensitive.Distinct().ToValueList(),
            DefinitionVersions = versions.Distinct().ToValueList(),
            Calendars = (await store.ListCalendarsAsync(cancellationToken)).Select(calendar => new CatalogCalendar(calendar.Owner, calendar.Code)).ToValueList(),
            Settings = (await store.ListSettingsAsync(cancellationToken))
                .Select(setting => new CatalogSetting(setting.Owner, setting.Key, setting.Scope, DataValue.Parse(setting.Value)))
                .ToValueList(),
            PublishedDefinitionKeys = (await store.PublishedKeysAsync(cancellationToken)).ToValueList(),
            MaxAutomaticSteps = options.Engine.MaxAutomaticSteps,
        };
        return [.. DefinitionValidator.Validate(parsed.Document, catalog).Findings, .. EngineSupport.Check(parsed.Document)];
    }

    private static Result<DefinitionDetailDto> Invalid(IEnumerable<ValidationFinding> findings) => Result.Failure<DefinitionDetailDto>(
        [.. findings.Select(finding => WorkflowErrors.Definition.Invalid with { Field = finding.Path, Message = $"{finding.Code}: {finding.Message}" })]);
}
