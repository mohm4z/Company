using System.Globalization;
using BB.Domain;
using BB.Domain.Errors;
using BB.Observability.Errors;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Google.Rpc;
using Grpc.Core;
using RpcStatus = Google.Rpc.Status;

namespace BB.Grpc;

/// <summary>
/// Errors across gRPC (Constitution 5.7, docs/plans/ERROR-HANDLING-PLAN.md §7, D14), both ways, so a gRPC client gets back
/// the same <see cref="Error"/> the server returned:
/// <list type="bullet">
/// <item><b>Server.</b> A handler's failed <see cref="Result"/> leaves as <c>throw result.ToRpcException()</c>: a
/// <c>google.rpc.Status</c> in the <c>grpc-status-details-bin</c> trailer with one <c>ErrorInfo</c> per error
/// (<c>reason</c> = the code, <c>domain</c> = its owner, <c>metadata</c> = its params plus the reserved
/// <see cref="KindKey"/>, <see cref="MessageKey"/>, <see cref="FieldKey"/>, <see cref="ErrorIdKey"/>) and a
/// <c>BadRequest</c> for the errors tied to a field; the gRPC status follows from the most severe kind
/// (<see cref="StatusCodeOf"/>).</item>
/// <item><b>Client.</b> <c>exception.ToErrors()</c> / <c>ToResult()</c>: the server's codes from its <c>ErrorInfo</c>; without
/// one, <c>UNAVAILABLE</c>, <c>DEADLINE_EXCEEDED</c>, <c>RESOURCE_EXHAUSTED</c> (circuit open, limits) and an unrequested
/// <c>CANCELLED</c> are <c>INT-PLT-0001</c> (dependency unavailable), anything else <c>SYS-PLT-0001</c>; both with the
/// error id the client interceptor logged (or the server's <c>error-id</c> trailer). The caller handles a
/// <see cref="Result"/>, never an <see cref="RpcException"/>.</item>
/// </list>
/// Metadata keys follow the <c>ErrorInfo</c> convention (<c>[a-z][a-zA-Z0-9-_]+</c>): the reserved keys have a hyphen, a
/// catalog's placeholder names are camelCase, so the two never meet.
/// </summary>
public static class GrpcErrors
{
    /// <summary>The trailer with the error id of a failure that was logged (server <c>INTERNAL</c>, or the client's own log).</summary>
    public const string ErrorIdTrailer = "error-id";

    /// <summary><c>ErrorInfo.metadata</c>: the error's kind, by its <see cref="ErrorType"/> name.</summary>
    public const string KindKey = "error-kind";

    /// <summary><c>ErrorInfo.metadata</c>: the English message (the server's <c>detail</c>), never an exception's text.</summary>
    public const string MessageKey = "error-message";

    /// <summary><c>ErrorInfo.metadata</c>: the request property the error belongs to, when it has one.</summary>
    public const string FieldKey = "error-field";

    /// <summary><c>ErrorInfo.metadata</c>: the error id of a logged failure (<c>Unavailable</c>, <c>Unexpected</c>).</summary>
    public const string ErrorIdKey = "error-id";

    private static readonly HashSet<string> ReservedKeys = new(StringComparer.Ordinal) { KindKey, MessageKey, FieldKey, ErrorIdKey };

    /// <summary>The gRPC status of an error kind (plan §7). Every <see cref="ErrorType"/> has one row.</summary>
    public static IReadOnlyDictionary<ErrorType, StatusCode> Statuses { get; } = new Dictionary<ErrorType, StatusCode>
    {
        [ErrorType.Validation] = StatusCode.InvalidArgument,
        [ErrorType.Unauthenticated] = StatusCode.Unauthenticated,
        [ErrorType.Forbidden] = StatusCode.PermissionDenied,
        [ErrorType.NotFound] = StatusCode.NotFound,
        // A conflict of ours is "the state changed or the value is in use": re-read and decide (gRPC's ABORTED).
        [ErrorType.Conflict] = StatusCode.Aborted,
        [ErrorType.PreconditionFailed] = StatusCode.FailedPrecondition,
        [ErrorType.PreconditionRequired] = StatusCode.FailedPrecondition,
        // Not RESOURCE_EXHAUSTED: the client's circuit breaker counts that one as the server's failure.
        [ErrorType.PayloadTooLarge] = StatusCode.InvalidArgument,
        [ErrorType.UriTooLong] = StatusCode.InvalidArgument,
        [ErrorType.Unprocessable] = StatusCode.FailedPrecondition,
        [ErrorType.TooManyRequests] = StatusCode.ResourceExhausted,
        [ErrorType.Unexpected] = StatusCode.Internal,
        [ErrorType.Unavailable] = StatusCode.Unavailable,
    };

    /// <summary>The gRPC status of <paramref name="kind"/>.</summary>
    public static StatusCode StatusCodeOf(ErrorType kind) =>
        Statuses.TryGetValue(kind, out var status) ? status : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown error kind.");

    /// <summary>
    /// The <c>google.rpc.Status</c> of failed errors: the status and message of the most severe kind (the server's
    /// <c>detail</c>; a fixed text for <c>Unexpected</c>), one <c>ErrorInfo</c> per error, one <c>BadRequest</c> with the
    /// field errors.
    /// </summary>
    public static RpcStatus ToRpcStatus(IReadOnlyCollection<Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A failed status needs at least one error.", nameof(errors));
        }

        var kind = ErrorProblems.Severity.First(k => errors.Any(e => e.Type == k));
        var first = errors.First(e => e.Type == kind);
        var status = new RpcStatus
        {
            Code = (int)StatusCodeOf(kind),
            Message = kind == ErrorType.Unexpected
                ? first.ErrorId is { } id ? $"{ErrorProblems.UnexpectedDetail} Error id: {id}" : ErrorProblems.UnexpectedDetail
                : first.Message,
        };
        foreach (var error in errors)
        {
            status.Details.Add(Any.Pack(ToErrorInfo(error)));
        }

        var fields = errors.Where(e => e.Field is not null).ToList();
        if (fields.Count > 0)
        {
            var badRequest = new BadRequest();
            badRequest.FieldViolations.AddRange(fields.Select(e => new BadRequest.Types.FieldViolation { Field = e.Field, Description = e.Message }));
            status.Details.Add(Any.Pack(badRequest));
        }

        return status;
    }

    /// <summary>The <c>google.rpc.Status</c> of a failed result.</summary>
    public static RpcStatus ToRpcStatus(this Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsSuccess
            ? throw new InvalidOperationException("A successful result has no failed status.")
            : ToRpcStatus(result.Errors);
    }

    /// <summary>
    /// What a gRPC service throws for a failed result (<c>throw result.ToRpcException()</c>). The error id of a logged
    /// failure also travels in the <see cref="ErrorIdTrailer"/> trailer; <paramref name="trailers"/> adds others.
    /// </summary>
    public static RpcException ToRpcException(this Result result, Metadata? trailers = null)
    {
        var status = result.ToRpcStatus();
        var metadata = trailers ?? [];
        if (metadata.Get(ErrorIdTrailer) is null && result.Errors.FirstOrDefault(e => e.ErrorId is not null)?.ErrorId is { } errorId)
        {
            metadata.Add(ErrorIdTrailer, errorId);
        }

        return status.ToRpcException(metadata);
    }

    /// <summary>An <see cref="RpcException"/> of <paramref name="status"/> (also in <c>grpc-status-details-bin</c>) with <paramref name="trailers"/>.</summary>
    public static RpcException ToRpcException(this RpcStatus status, Metadata? trailers = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        var metadata = trailers ?? [];
        metadata.SetRpcStatus(status);
        return new RpcException(new global::Grpc.Core.Status((StatusCode)status.Code, status.Message), metadata);
    }

    /// <summary>The errors of a failed call, as the server returned them or as the transport failure means (see the class).</summary>
    public static IReadOnlyList<Error> ToErrors(this RpcException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var errorId = Empty(exception.Trailers.GetValue(ErrorIdTrailer));
        var status = exception.GetRpcStatus();
        if (status is not null && ErrorsOf(status, errorId) is { Count: > 0 } received)
        {
            return received;
        }

        return [Transport(exception.StatusCode, errorId)];
    }

    /// <summary>The most severe error of a failed call (<see cref="ToErrors"/>).</summary>
    public static Error ToError(this RpcException exception)
    {
        var errors = exception.ToErrors();
        return errors.First(e => e.Type == ErrorProblems.Severity.First(k => errors.Any(x => x.Type == k)));
    }

    /// <summary>A failed result of the call's errors.</summary>
    public static Result ToResult(this RpcException exception) => Result.Failure([.. exception.ToErrors()]);

    /// <summary>A failed result of the call's errors, typed for the caller's use case.</summary>
    public static Result<T> ToResult<T>(this RpcException exception) => Result.Failure<T>([.. exception.ToErrors()]);

    /// <summary>
    /// The errors carried by a <c>google.rpc.Status</c> as <see cref="ToRpcStatus(IReadOnlyCollection{Error})"/> writes it
    /// (also when it travels in a reply field, as Integration's <c>CallInfo.error_status</c> does). Entries whose reason
    /// is not a well-formed code are ignored; an empty list means the status carried none.
    /// </summary>
    public static IReadOnlyList<Error> ErrorsOf(RpcStatus status, string? errorId = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        var fallbackKind = KindOf((StatusCode)status.Code);
        var errors = new List<Error>();
        foreach (var detail in status.Details)
        {
            if (!detail.TryUnpack<ErrorInfo>(out var info))
            {
                continue;
            }

            var metadata = info.Metadata;
            var kind = metadata.TryGetValue(KindKey, out var name) && System.Enum.TryParse<ErrorType>(name, ignoreCase: false, out var parsed) && System.Enum.IsDefined(parsed)
                ? parsed
                : fallbackKind;
            var message = metadata.TryGetValue(MessageKey, out var text) && !string.IsNullOrWhiteSpace(text) ? text : status.Message;
            var parameters = metadata
                .Where(entry => !ReservedKeys.Contains(entry.Key))
                .ToDictionary(entry => entry.Key, entry => (object)entry.Value, StringComparer.Ordinal);
            var id = metadata.TryGetValue(ErrorIdKey, out var own) && !string.IsNullOrEmpty(own)
                ? own
                : kind is ErrorType.Unavailable or ErrorType.Unexpected ? errorId : null;
            var field = metadata.TryGetValue(FieldKey, out var named) ? named : null;
            if (Error.Received(info.Reason, kind, message, field, parameters, id) is { } error)
            {
                errors.Add(error);
            }
        }

        return errors;
    }

    /// <summary>The errors of a <c>google.rpc.Status</c> in its binary form (<see cref="ToRpcStatus(IReadOnlyCollection{Error})"/>'s <c>ToByteString()</c>).</summary>
    public static IReadOnlyList<Error> ErrorsOf(ByteString status, string? errorId = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (status.IsEmpty)
        {
            return [];
        }

        try
        {
            return ErrorsOf(RpcStatus.Parser.ParseFrom(status), errorId);
        }
        catch (InvalidProtocolBufferException)
        {
            return [];
        }
    }

    /// <summary>True when the status carries at least one error made by <see cref="ToRpcStatus(IReadOnlyCollection{Error})"/>.</summary>
    internal static bool CarriesErrors(RpcException exception) =>
        exception.GetRpcStatus() is { } status && ErrorsOf(status).Count > 0;

    /// <summary>True for the statuses that mean "the dependency did not answer" (plan §7).</summary>
    internal static bool IsUnavailable(StatusCode status) =>
        status is StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.ResourceExhausted or StatusCode.Cancelled;

    private static ErrorInfo ToErrorInfo(Error error)
    {
        var info = new ErrorInfo { Reason = error.Code, Domain = error.Code.Length >= 7 ? error.Code[4..7] : string.Empty };
        foreach (var (name, value) in error.Params)
        {
            info.Metadata[name] = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        info.Metadata[KindKey] = error.Type.ToString();
        info.Metadata[MessageKey] = error.Type == ErrorType.Unexpected ? ErrorProblems.UnexpectedDetail : error.Message;
        if (error.Field is { } field)
        {
            info.Metadata[FieldKey] = field;
        }

        if (error.ErrorId is { } errorId)
        {
            info.Metadata[ErrorIdKey] = errorId;
        }

        return info;
    }

    private static Error Transport(StatusCode status, string? errorId)
    {
        var error = IsUnavailable(status) ? PlatformErrorCodes.Dependency.Unavailable.ToError() : PlatformErrorCodes.Unexpected.ToError();
        return error with { ErrorId = errorId };
    }

    /// <summary>The kind of an <c>ErrorInfo</c> that does not name one (a server of another version).</summary>
    private static ErrorType KindOf(StatusCode status) => status switch
    {
        StatusCode.InvalidArgument or StatusCode.OutOfRange => ErrorType.Validation,
        StatusCode.Unauthenticated => ErrorType.Unauthenticated,
        StatusCode.PermissionDenied => ErrorType.Forbidden,
        StatusCode.NotFound => ErrorType.NotFound,
        StatusCode.Aborted or StatusCode.AlreadyExists => ErrorType.Conflict,
        StatusCode.FailedPrecondition => ErrorType.Unprocessable,
        StatusCode.ResourceExhausted => ErrorType.TooManyRequests,
        StatusCode.Unavailable or StatusCode.DeadlineExceeded => ErrorType.Unavailable,
        _ => ErrorType.Unexpected,
    };

    private static string? Empty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
