import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useId, type ReactNode } from 'react';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Button, Dialog, FormField, FormSelect, type SelectOption } from '@shared/ui';
import { customerFormSchema, emptyCustomerForm, type CustomerFormValues } from '../schema';
import styles from './CustomerFormDialog.module.scss';

export interface CustomerFormDialogProps {
  open: boolean;
  title: ReactNode;
  /** Values to start from (edit) or undefined (create). */
  initialValues?: CustomerFormValues;
  /** Choices of the default-warehouse drop-down; undefined while they load. */
  warehouseOptions: readonly SelectOption[] | undefined;
  /** Text under the drop-down (where the list comes from, or why it is empty). */
  warehouseHint: ReactNode;
  isPending: boolean;
  /** Server-side field errors (values are i18n keys or plain text), applied to the matching inputs. */
  fieldErrors?: Partial<Record<keyof CustomerFormValues, string>>;
  /** Server error that belongs to no field, rendered above the form. */
  formError?: ReactNode;
  onSubmit: (values: CustomerFormValues) => void;
  onClose: () => void;
}

/** Create/edit form in a modal. Presentational: props in, events out. No API calls. */
export function CustomerFormDialog({
  open,
  title,
  initialValues,
  warehouseOptions,
  warehouseHint,
  isPending,
  fieldErrors,
  formError,
  onSubmit,
  onClose,
}: CustomerFormDialogProps) {
  const { t } = useTranslation('sales');
  const formId = useId();
  const form = useForm<CustomerFormValues>({
    resolver: zodResolver(customerFormSchema),
    defaultValues: initialValues ?? emptyCustomerForm,
  });
  const { reset, setError } = form;

  // A new dialog session (open, or a different customer) starts from fresh values.
  useEffect(() => {
    if (open) reset(initialValues ?? emptyCustomerForm);
  }, [open, initialValues, reset]);

  useEffect(() => {
    for (const [field, message] of Object.entries(fieldErrors ?? {})) {
      if (message && field) setError(field as keyof CustomerFormValues, { type: 'server', message });
    }
  }, [fieldErrors, setError]);

  const translateError = (message: string) => (message.startsWith('customers.') ? t(message) : message);

  return (
    <Dialog
      open={open}
      onClose={() => !isPending && onClose()}
      title={title}
      footer={
        <>
          <Button onClick={onClose} disabled={isPending}>
            {t('common:actions.cancel')}
          </Button>
          <Button type="submit" form={formId} variant="primary" isLoading={isPending}>
            {t('common:actions.save')}
          </Button>
        </>
      }
    >
      {formError}
      <FormProvider {...form}>
        <form id={formId} className={styles.form} noValidate onSubmit={form.handleSubmit(onSubmit)}>
          <FormField<CustomerFormValues> name="name" label={t('customers.fields.name')} required autoComplete="name" translateError={translateError} />
          <FormField<CustomerFormValues> name="email" label={t('customers.fields.email')} required type="email" dir="ltr" autoComplete="email" translateError={translateError} />
          <FormField<CustomerFormValues> name="phone" label={t('customers.fields.phone')} required type="tel" dir="ltr" autoComplete="tel" translateError={translateError} />
          <FormField<CustomerFormValues>
            name="taxNumber"
            label={t('customers.fields.taxNumber')}
            dir="ltr"
            autoComplete="off"
            hint={t('customers.taxNumberHint')}
            translateError={translateError}
          />
          {/* Mounted once the options exist, so the select can show the customer's current warehouse. */}
          {warehouseOptions ? (
            <FormSelect<CustomerFormValues>
              name="defaultWarehouseId"
              label={t('customers.fields.defaultWarehouse')}
              options={warehouseOptions}
              placeholder={t('customers.noWarehouse')}
              hint={warehouseHint}
              translateError={translateError}
            />
          ) : (
            <p className={styles.loading}>{t('customers.warehousesLoading')}</p>
          )}
        </form>
      </FormProvider>
    </Dialog>
  );
}
