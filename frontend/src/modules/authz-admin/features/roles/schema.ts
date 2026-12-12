import { z } from 'zod';

/** Same rules as the Authorization Role aggregate. Messages are i18n keys in the `authz-admin` namespace. */
export const roleFormSchema = z.object({
  name: z.string().trim().min(1, 'roles.validation.nameRequired').max(100, 'roles.validation.nameTooLong'),
  description: z.string().trim().max(500, 'roles.validation.descriptionTooLong'),
  permissions: z.array(z.string()),
});

export type RoleFormValues = z.infer<typeof roleFormSchema>;

export const emptyRoleForm: RoleFormValues = { name: '', description: '', permissions: [] };
