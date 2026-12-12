import { z } from 'zod';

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
