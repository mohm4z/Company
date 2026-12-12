using BB.Application.Messaging;
using BB.Domain;
using Identity.Application.Abstractions;
using Identity.Application.Features.Account;
using Identity.Domain.Errors;
using Identity.Domain.Users;

namespace Identity.Application.Features.Users.Commands.RevokeUserSessions;

/// <summary>Handles <see cref="RevokeUserSessionsCommand"/>. Returns how many sessions were revoked.</summary>
public sealed class RevokeUserSessionsCommandHandler(IUserRepository users, ISessionStore sessions, IOutbox outbox, IUnitOfWork unitOfWork, IClock clock)
{
    /// <summary>The user has no such session (the session id is not in the message: Constitution 5.4).</summary>
    public static readonly Error SessionNotFound = IdentityErrorCodes.User.Session.NotFound.ToError();

    public async Task<Result<int>> Handle(RevokeUserSessionsCommand command, CancellationToken cancellationToken)
    {
        var id = new UserId(command.UserId);
        if (await users.GetByIdAsync(id, cancellationToken) is null)
        {
            return UserErrors.NotFound(id);
        }

        int revoked;
        if (command.SessionId is { } sessionId)
        {
            if (!await sessions.RevokeAsync(id, sessionId, cancellationToken))
            {
                return SessionNotFound;
            }

            revoked = 1;
        }
        else
        {
            revoked = await sessions.RevokeAllAsync(id, cancellationToken);
        }

        outbox.EnqueueSessionRevoked(id, command.SessionId, SecurityReasons.Administrator, clock.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return revoked;
    }
}
