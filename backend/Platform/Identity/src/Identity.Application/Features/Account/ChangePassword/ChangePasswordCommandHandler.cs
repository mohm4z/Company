using BB.Application.Messaging;
using BB.Domain;
using Identity.Application.Abstractions;
using Identity.Domain.Errors;
using Identity.Domain.Users;
using Identity.Domain.Users.Policies;

namespace Identity.Application.Features.Account.ChangePassword;

/// <summary>
/// Handles <see cref="ChangePasswordCommand"/>. A failed <see cref="Result"/> means the new password breaks the policy
/// (400). Otherwise the value says whether the current password was accepted; on success the user is signed in.
/// </summary>
public sealed class ChangePasswordCommandHandler(
    CredentialVerifier verifier, IPasswordHasher hasher, PasswordPolicy passwordPolicy, IOutbox outbox, IUnitOfWork unitOfWork, IClock clock)
{
    public const string NewPasswordField = "NewPassword";

    public static readonly Error MustDiffer = IdentityErrorCodes.User.Password.Unchanged.ToError(NewPasswordField);

    public async Task<Result<SignInResult>> Handle(ChangePasswordCommand command, CancellationToken cancellationToken)
    {
        // Policy first: it needs no secret, so a 400 here reveals nothing about the account.
        var policy = passwordPolicy.Validate(command.NewPassword, NewPasswordField);
        if (policy.IsFailure)
        {
            return Result.Failure<SignInResult>([.. policy.Errors]);
        }

        var check = await verifier.VerifyAsync(command.UserName, command.CurrentPassword, cancellationToken);
        if (!check.IsValid)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return check.Failure!;
        }

        var user = check.User!;
        if (hasher.Verify(user.Credential!.PasswordHash, command.NewPassword!) != PasswordVerification.Failed)
        {
            return MustDiffer;
        }

        var now = clock.UtcNow;
        var changed = user.ChangePassword(hasher.Hash(command.NewPassword!), now);
        if (changed.IsFailure)
        {
            return Result.Failure<SignInResult>([.. changed.Errors]);
        }

        user.RecordSuccessfulSignIn(now);
        outbox.EnqueuePasswordChanged(user, byAdministrator: false, now);
        outbox.EnqueueSignInSucceeded(user, SecurityEventMessages.MethodPassword, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return SignInResult.Succeeded(user.Id.Value);
    }
}
