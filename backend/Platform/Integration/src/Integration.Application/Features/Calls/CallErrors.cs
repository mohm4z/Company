using BB.Domain;
using Integration.Domain.Errors;

namespace Integration.Application.Features.Calls;

/// <summary>Errors of the calls log, built from the Integration catalog (<see cref="IntegrationErrorCodes"/>).</summary>
public static class CallErrors
{
    public static readonly Error CursorInvalid = IntegrationErrorCodes.CallLog.Cursor.Invalid.ToError();

    public static readonly Error RangeInvalid = IntegrationErrorCodes.CallLog.Range.Invalid.ToError();

    public static Error NotFound(Guid id) => IntegrationErrorCodes.CallLog.NotFound.ToError();
}
