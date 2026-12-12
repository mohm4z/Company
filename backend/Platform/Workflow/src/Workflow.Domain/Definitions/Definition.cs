using BB.Domain;
using Workflow.Domain.Definitions.Graph;
using Workflow.Domain.Definitions.Model;

namespace Workflow.Domain.Definitions;

/// <summary>
/// One version of a definition as it is stored. A draft can be replaced; a published version never changes, because
/// running cases are pinned to it.
/// </summary>
public sealed class Definition : IVersioned
{
    public const string DefaultScope = "*";

    internal Definition()
    {
    }

    public Guid Id { get; internal set; }

    public string Key { get; internal set; } = string.Empty;

    public int Version { get; internal set; }

    public string Scope { get; internal set; } = DefaultScope;

    public string Owner { get; internal set; } = string.Empty;

    public DefinitionStatus Status { get; internal set; }

    /// <summary>`key|scope` while published, else null: the unique key that allows one published version per key and scope.</summary>
    public string? LiveSlot { get; internal set; }

    public string NameEn { get; internal set; } = string.Empty;

    public string NameAr { get; internal set; } = string.Empty;

    public bool UsesStarter { get; internal set; }

    /// <summary>The document as JSON, written by the serializer.</summary>
    public string Document { get; internal set; } = string.Empty;

    public string DocumentHash { get; internal set; } = string.Empty;

    public Guid? CreatedBy { get; internal set; }

    public DateTime CreatedAt { get; internal set; }

    public Guid? PublishedBy { get; internal set; }

    public DateTime? PublishedAt { get; internal set; }

    public DateTime? RetiredAt { get; internal set; }

    public long RowVersion { get; internal set; }

    long IVersioned.Version => RowVersion;

    public Result ReplaceDraft(DefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Status != DefinitionStatus.Draft)
        {
            return Result.Failure(WorkflowErrors.Definition.NotDraft);
        }

        if (document.Key != Key || document.Owner != Owner)
        {
            return Result.Failure(WorkflowErrors.Definition.OwnerMismatch);
        }

        var hash = DefinitionHash.Of(document);
        if (hash != DocumentHash)
        {
            NameEn = document.Name.En;
            NameAr = document.Name.Ar;
            Document = DefinitionSerializer.Serialize(document);
            DocumentHash = hash;
            UsesStarter = new CompiledDefinition(document).UsesStarter;
            RowVersion++;
        }

        return Result.Success();
    }

    public static Definition Draft(DefinitionDocument document, string scope, int version, Guid? createdBy, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new Definition
        {
            Id = Guid.NewGuid(),
            Key = document.Key,
            Version = version,
            Scope = scope,
            Owner = document.Owner,
            Status = DefinitionStatus.Draft,
            NameEn = document.Name.En,
            NameAr = document.Name.Ar,
            UsesStarter = new CompiledDefinition(document).UsesStarter,
            Document = DefinitionSerializer.Serialize(document),
            DocumentHash = DefinitionHash.Of(document),
            CreatedBy = createdBy,
            CreatedAt = now,
            RowVersion = 1,
        };
    }

    public Result Publish(Guid? publishedBy, DateTime now)
    {
        if (Status != DefinitionStatus.Draft)
        {
            return Result.Failure(WorkflowErrors.Definition.NotDraft);
        }

        Status = DefinitionStatus.Published;
        LiveSlot = Key + "|" + Scope;
        PublishedBy = publishedBy;
        PublishedAt = now;
        RowVersion++;
        return Result.Success();
    }

    /// <summary>Takes the version out of use for new cases; the cases pinned to it go on.</summary>
    public Result Retire(DateTime now)
    {
        if (Status != DefinitionStatus.Published)
        {
            return Result.Failure(WorkflowErrors.Definition.NotPublished);
        }

        Status = DefinitionStatus.Retired;
        LiveSlot = null;
        RetiredAt = now;
        RowVersion++;
        return Result.Success();
    }
}
