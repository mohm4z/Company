import { z } from 'zod';

/** Same rules as the backend Customer aggregate. Messages are i18n keys in the `sales` namespace. */
export const customerFormSchema = z.object({
  name: z.string().trim().min(1, 'customers.validation.nameRequired').max(200, 'customers.validation.nameTooLong'),
  email: z
    .string()
    .trim()
    .min(1, 'customers.validation.emailRequired')
    .max(254, 'customers.validation.emailInvalid')
    .regex(/^[^@\s]+@[^@\s]+\.[^@\s]+$/, 'customers.validation.emailInvalid'),
  phone: z
    .string()
    .trim()
    .min(1, 'customers.validation.phoneRequired')
    .max(30, 'customers.validation.phoneInvalid')
    .regex(/^\+?[0-9 ()-]{5,}$/, 'customers.validation.phoneInvalid'),
  /** Warehouse id from the drop-down; '' = no default warehouse. */
  defaultWarehouseId: z.string(),
  /** Optional; '' = none. Checked with the tax registry on save (the backend waits for the answer). */
  taxNumber: z
    .string()
    .trim()
    .regex(/^([A-Za-z0-9-]{3,30})?$/, 'customers.validation.taxNumberInvalid'),
});

export type CustomerFormValues = z.infer<typeof customerFormSchema>;

export const emptyCustomerForm: CustomerFormValues = { name: '', email: '', phone: '', defaultWarehouseId: '', taxNumber: '' };
