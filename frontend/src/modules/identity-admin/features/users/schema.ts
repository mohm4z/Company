import { z } from 'zod';
import { ErrorCodes, type ErrorCodeMap } from '@shared/api/problemDetails';

/**
 * Same rules as the Identity User aggregate. Messages are i18n keys in the `identity-admin` namespace. The password
 * policy (length, character classes) is checked by the server only, which reads it from configuration.
 */

const displayName = z.string().trim().min(1, 'users.validation.displayNameRequired').max(200, 'users.validation.displayNameTooLong');
const email = z.string().trim().min(1, 'users.validation.emailRequired').email('users.validation.emailInvalid');

export const createUserSchema = z.object({
  userName: z
    .string()
    .trim()
    .toLowerCase()
    .min(1, 'users.validation.userNameRequired')
    .regex(/^[a-z0-9][a-z0-9._@-]{2,63}$/, 'users.validation.userNameInvalid'),
  displayName,
  email,
  initialPassword: z.string().min(1, 'users.validation.passwordRequired'),
});

export type CreateUserFormValues = z.infer<typeof createUserSchema>;

export const emptyCreateUserForm: CreateUserFormValues = { userName: '', displayName: '', email: '', initialPassword: '' };

export const editUserSchema = z.object({ displayName, email });

export type EditUserFormValues = z.infer<typeof editUserSchema>;

export const resetPasswordSchema = z.object({ newPassword: z.string().min(1, 'users.validation.passwordRequired') });

export type ResetPasswordFormValues = z.infer<typeof resetPasswordSchema>;

/** Password policy codes from Identity, on the password field of the form that sent it. */
const passwordCodes = (field: string): ErrorCodeMap => ({
  [ErrorCodes.Identity.User.Password.TooShort]: [field, 'users.validation.passwordTooShort'],
  [ErrorCodes.Identity.User.Password.TooLong]: [field, 'users.validation.passwordTooLong'],
  [ErrorCodes.Identity.User.Password.NeedsUppercase]: [field, 'users.validation.passwordUppercase'],
  [ErrorCodes.Identity.User.Password.NeedsLowercase]: [field, 'users.validation.passwordLowercase'],
  [ErrorCodes.Identity.User.Password.NeedsDigit]: [field, 'users.validation.passwordDigit'],
  [ErrorCodes.Identity.User.Password.NeedsSymbol]: [field, 'users.validation.passwordSymbol'],
});

const profileCodes: ErrorCodeMap = {
  [ErrorCodes.Identity.User.Email.Required]: ['email', 'users.validation.emailRequired'],
  [ErrorCodes.Identity.User.Email.Invalid]: ['email', 'users.validation.emailInvalid'],
  [ErrorCodes.Identity.User.Email.Taken]: ['email', 'users.validation.emailTaken'],
  [ErrorCodes.Identity.User.DisplayName.Required]: ['displayName', 'users.validation.displayNameRequired'],
  [ErrorCodes.Identity.User.DisplayName.TooLong]: ['displayName', 'users.validation.displayNameTooLong'],
};

/** Server error codes → translated field messages, per form. */
export const userErrorCodes = {
  create: {
    ...profileCodes,
    ...passwordCodes('initialPassword'),
    [ErrorCodes.Identity.User.UserName.Required]: ['userName', 'users.validation.userNameRequired'],
    [ErrorCodes.Identity.User.UserName.Invalid]: ['userName', 'users.validation.userNameInvalid'],
    [ErrorCodes.Identity.User.UserName.Taken]: ['userName', 'users.validation.userNameTaken'],
  },
  edit: profileCodes,
  resetPassword: passwordCodes('newPassword'),
} satisfies Record<string, ErrorCodeMap>;
