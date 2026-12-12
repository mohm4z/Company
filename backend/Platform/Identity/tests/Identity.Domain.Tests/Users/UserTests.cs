using Identity.Domain.Errors;
using Identity.Domain.Users;
using Identity.Domain.Users.Enums;
using Identity.Domain.Users.Policies;

namespace Identity.Domain.Tests.Users;

public class UserTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
    private static readonly LockoutPolicy Lockout = new() { MaxFailedAttempts = 3, LockoutDuration = TimeSpan.FromMinutes(15) };

    private static User NewUser(bool mustChange = false) =>
        User.CreateLocal("Jane.Doe", "Jane@Company.Local", "Jane Doe", "hash", mustChange, Now).Value;

    [Fact]
    public void CreateLocal_normalizes_user_name_and_email_to_lower_case()
    {
        var user = NewUser();

        Assert.Equal("jane.doe", user.UserName);
        Assert.Equal("jane@company.local", user.Email);
        Assert.Equal(UserSource.Local, user.Source);
        Assert.True(user.IsActive);
        Assert.Equal("hash", user.Credential!.PasswordHash);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ab")]
    [InlineData("has space")]
    [InlineData("-starts-with-dash")]
    public void CreateLocal_rejects_invalid_user_names(string? userName)
    {
        var result = User.CreateLocal(userName, "a@b.co", "Name", "hash", false, Now);
        var code = userName is null ? IdentityErrorCodes.User.UserName.Required.Code : IdentityErrorCodes.User.UserName.Invalid.Code;

        Assert.Contains(result.Errors, e => e.Code == code && e.Field == "UserName");
    }

    [Fact]
    public void CreateLocal_reports_all_field_errors_at_once()
    {
        var result = User.CreateLocal("", "not-an-email", "", "hash", false, Now);

        Assert.Equal(["UserName", "Email", "DisplayName"], result.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Wrong_passwords_lock_the_account_at_the_limit_and_return_its_end()
    {
        var user = NewUser();

        Assert.Null(user.RecordFailedSignIn(Now, Lockout));
        Assert.Null(user.RecordFailedSignIn(Now, Lockout));
        var lockedUntil = user.RecordFailedSignIn(Now, Lockout);

        Assert.Equal(Now.AddMinutes(15), lockedUntil);
        Assert.True(user.IsLockedOut(Now.AddMinutes(14)));
        Assert.False(user.IsLockedOut(Now.AddMinutes(15)));
    }

    [Fact]
    public void A_successful_sign_in_resets_the_failure_count()
    {
        var user = NewUser();
        user.RecordFailedSignIn(Now, Lockout);
        user.RecordFailedSignIn(Now, Lockout);

        user.RecordSuccessfulSignIn(Now);

        Assert.Equal(0, user.Credential!.FailedAttempts);
        Assert.Equal(Now, user.LastSignInAtUtc);
        Assert.Null(user.RecordFailedSignIn(Now, Lockout));
    }

    [Fact]
    public void Unlock_ends_a_lockout_and_reports_whether_there_was_one()
    {
        var user = NewUser();
        Assert.False(user.Unlock(Now));

        for (var i = 0; i < Lockout.MaxFailedAttempts; i++)
        {
            user.RecordFailedSignIn(Now, Lockout);
        }

        Assert.True(user.Unlock(Now));
        Assert.False(user.IsLockedOut(Now));
    }

    [Fact]
    public void ResetPassword_sets_a_temporary_password_and_unlocks()
    {
        var user = NewUser();
        for (var i = 0; i < Lockout.MaxFailedAttempts; i++)
        {
            user.RecordFailedSignIn(Now, Lockout);
        }

        Assert.True(user.ResetPassword("temp-hash", Now.AddMinutes(1)).IsSuccess);

        Assert.True(user.Credential!.MustChangePassword);
        Assert.Equal("temp-hash", user.Credential.PasswordHash);
        Assert.False(user.IsLockedOut(Now.AddMinutes(1)));
    }

    [Fact]
    public void ChangePassword_clears_the_must_change_flag()
    {
        var user = NewUser(mustChange: true);

        user.ChangePassword("new-hash", Now);

        Assert.False(user.Credential!.MustChangePassword);
        Assert.Equal("new-hash", user.Credential.PasswordHash);
        Assert.Equal(Now, user.Credential.PasswordChangedAtUtc);
    }

    [Fact]
    public void Disable_and_Enable_report_whether_anything_changed()
    {
        var user = NewUser();

        Assert.True(user.Disable(Now));
        Assert.False(user.Disable(Now));
        Assert.Equal(UserStatus.Disabled, user.Status);
        Assert.True(user.Enable(Now));
        Assert.False(user.Enable(Now));
        Assert.True(user.IsActive);
    }

    [Fact]
    public void UpdateProfile_keeps_the_user_name()
    {
        var user = NewUser();

        Assert.True(user.UpdateProfile("NEW@company.local", "New Name", Now).IsSuccess);

        Assert.Equal("jane.doe", user.UserName);
        Assert.Equal("new@company.local", user.Email);
        Assert.Equal("New Name", user.DisplayName);
        Assert.Equal(Now, user.UpdatedAtUtc);
    }

    [Fact]
    public void An_external_login_can_be_linked_only_once()
    {
        var user = NewUser();

        Assert.True(user.LinkExternalLogin("corp-sso", "abc-123", Now).IsSuccess);
        Assert.True(user.LinkExternalLogin("corp-sso", "abc-123", Now).IsFailure);
        Assert.Single(user.ExternalLogins);
    }

    [Fact]
    public void A_profile_change_moves_the_version_on_but_sign_in_bookkeeping_does_not()
    {
        // Round-2 B-01: only changes a person makes count; a user signing in must not make an administrator's open form stale.
        var user = NewUser();
        Assert.Equal(1, user.Version);

        user.RecordSuccessfulSignIn(Now);
        user.RecordFailedSignIn(Now, Lockout);
        Assert.Equal(1, user.Version);

        Assert.True(user.UpdateProfile("jane@company.local", "Jane D.", Now).IsSuccess);
        Assert.Equal(2, user.Version);
    }
}
