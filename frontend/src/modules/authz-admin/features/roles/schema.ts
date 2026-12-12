import { z } from 'zod';
import { ErrorCodes, type ErrorCodeMap } from '@shared/api/problemDetails';

/** Same rules as the Authorization Role aggregate. Messages are i18n keys in the `authz-admin` namespace. */
export const roleFormSchema = z.object({
  name: z.string().trim().min(1, 'roles.validation.nameRequired').max(100, 'roles.validation.nameTooLong'),
  description: z.string().trim().max(500, 'roles.validation.descriptionTooLong'),
  permissions: z.array(z.string()),
});

export type RoleFormValues = z.infer<typeof roleFormSchema>;

export const emptyRoleForm: RoleFormValues = { name: '', description: '', permissions: [] };

/** Server error codes → translated field messages. */
export const roleErrorCodes: ErrorCodeMap = {
  [ErrorCodes.Authorization.Role.Name.Required]: ['name', 'roles.validation.nameRequired'],
  [ErrorCodes.Authorization.Role.Name.TooLong]: ['name', 'roles.validation.nameTooLong'],
  [ErrorCodes.Authorization.Role.Name.Taken]: ['name', 'roles.validation.nameTaken'],
  [ErrorCodes.Authorization.Role.Description.TooLong]: ['description', 'roles.validation.descriptionTooLong'],
  [ErrorCodes.Authorization.Role.Permission.Unknown]: ['permissions', 'roles.validation.permissionUnknown'],
  [ErrorCodes.Authorization.Role.SystemReadOnly]: ['', 'roles.validation.systemRole'],
};
