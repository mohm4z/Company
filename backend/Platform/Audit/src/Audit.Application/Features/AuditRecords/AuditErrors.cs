using Audit.Domain.Errors;
using BB.Domain;

namespace Audit.Application.Features.AuditRecords;

/// <summary>Errors of the audit queries, built from the Audit catalog (<see cref="AuditErrorCodes"/>).</summary>
public static class AuditErrors
{
    public const int MaxPageSize = 100;

    public static readonly Error PageSize = AuditErrorCodes.Record.PageSize.OutOfRange.ToError(("max", MaxPageSize));

    public static readonly Error Range = AuditErrorCodes.Record.Range.Invalid.ToError();

    public static readonly Error Cursor = AuditErrorCodes.Record.Cursor.Invalid.ToError();

    public static readonly Error Category = AuditErrorCodes.Record.Category.Unknown.ToError();

    public static readonly Error EntityKey = AuditErrorCodes.Record.EntityKey.Required.ToError();

    public static readonly Error NotFound = AuditErrorCodes.Record.NotFound.ToError();
}
