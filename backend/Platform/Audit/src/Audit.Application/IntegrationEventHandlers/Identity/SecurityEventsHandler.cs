using System.Diagnostics;
using System.Globalization;
using Audit.Application.Abstractions;
using Audit.Domain.AuditRecords;
using Audit.Domain.AuditRecords.ValueObjects;
using Audit.Domain.AuditUsers;
using Identity.Contracts.SecurityEvents;

namespace Audit.Application.IntegrationEventHandlers.Identity;

/// <summary>
/// Turns Identity's security events (<c>identity.security-events.v1</c>) into audit records of category <c>Security</c>.
/// The record is about the user (<c>User</c> / user id / user name). The actor is that user for what they did themselves
/// (sign-in, failed sign-in, lockout, own password change); the platform for an expired session; and "unknown" when an
/// administrator acted, because the event does not name them (docs/plans/AUDIT-PLAN.md §14). Names come from the event, or from
/// the user copy for events that carry only an id. Does not save: the consumer saves once, with its inbox row.
/// <para>
/// The record's correlation id is the current trace id: the consumer handles the event inside the trace of the request
/// that caused it (its <c>traceparent</c> header, docs/plans/LOGGING-PLAN.md §7), so the record and the request's logs share
/// one id, as data-change records already do.
/// </para>
/// </summary>
public sealed class SecurityEventsHandler(IAuditRecordRepository records, IAuditUserRepository users, IClock clock)
{
    public const string Service = "Identity";
    public const string UserEntity = "User";

    public static class DetailKeys
    {
        public const string Method = "method";
        public const string Reason = "reason";
        public const string UserName = "userName";
        public const string LockedUntilUtc = "lockedUntilUtc";
        public const string ByAdministrator = "byAdministrator";
        public const string SessionId = "sessionId";
    }

    public async Task HandleAsync(SignInSucceeded e, CancellationToken cancellationToken)
    {
        var user = await FindAsync(e.UserId, cancellationToken);
        Add(nameof(SignInSucceeded), e.UserId, e.UserName, Actor.ForUser(e.UserId, user?.Name ?? e.UserName),
            new() { [DetailKeys.Method] = e.Method }, e.OccurredAtUtc);
    }

    public async Task HandleAsync(SignInFailed e, CancellationToken cancellationToken)
    {
        var details = new Dictionary<string, string?> { [DetailKeys.Reason] = e.Reason, [DetailKeys.UserName] = e.UserName };
        if (e.UserId is not { } userId)
        {
            // Nobody has this user name: there is no user to attach the record to.
            records.Add(AuditRecord.RecordSecurityEvent(Service, nameof(SignInFailed),
                EntityReference.Create(UserEntity, null, e.UserName), Actor.ForAnonymous(e.UserName), details, e.OccurredAtUtc, clock.UtcNow,
                CurrentCorrelationId()));
            return;
        }

        var user = await FindAsync(userId, cancellationToken);
        Add(nameof(SignInFailed), userId, e.UserName, Actor.ForUser(userId, user?.Name ?? e.UserName), details, e.OccurredAtUtc);
    }

    public async Task HandleAsync(UserLockedOut e, CancellationToken cancellationToken)
    {
        var user = await FindAsync(e.UserId, cancellationToken);
        Add(nameof(UserLockedOut), e.UserId, e.UserName, Actor.ForUser(e.UserId, user?.Name ?? e.UserName),
            new() { [DetailKeys.LockedUntilUtc] = Format(e.LockedUntilUtc) }, e.OccurredAtUtc);
    }

    public async Task HandleAsync(PasswordChanged e, CancellationToken cancellationToken)
    {
        var user = await FindAsync(e.UserId, cancellationToken);
        var actor = e.ByAdministrator ? Actor.ForUnknown() : Actor.ForUser(e.UserId, user?.Name);
        Add(nameof(PasswordChanged), e.UserId, user?.UserName, actor,
            new() { [DetailKeys.ByAdministrator] = e.ByAdministrator ? "true" : "false" }, e.OccurredAtUtc);
    }

    public async Task HandleAsync(SessionRevoked e, CancellationToken cancellationToken)
    {
        var user = await FindAsync(e.UserId, cancellationToken);
        var actor = e.Reason == "SessionExpired" ? Actor.ForSystem(Service) : Actor.ForUnknown();
        Add(nameof(SessionRevoked), e.UserId, user?.UserName, actor,
            new() { [DetailKeys.Reason] = e.Reason, [DetailKeys.SessionId] = e.SessionId }, e.OccurredAtUtc);
    }

    private Task<AuditUser?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        users.GetByIdAsync(new AuditUserId(userId), cancellationToken);

    private void Add(string action, Guid userId, string? userName, Actor actor, Dictionary<string, string?> details, DateTime occurredAtUtc) =>
        records.Add(AuditRecord.RecordSecurityEvent(Service, action,
            EntityReference.Create(UserEntity, userId.ToString(), userName), actor, details, occurredAtUtc, clock.UtcNow,
            CurrentCorrelationId()));

    /// <summary>The W3C trace id of the current activity (the consumed message's), as data-change records use it.</summary>
    private static string? CurrentCorrelationId() => Activity.Current switch
    {
        null => null,
        { IdFormat: ActivityIdFormat.W3C } activity => activity.TraceId.ToHexString(),
        var activity => activity.RootId,
    };

    private static string Format(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
}
