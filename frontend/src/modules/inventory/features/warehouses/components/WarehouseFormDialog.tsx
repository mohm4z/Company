import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useId, type ReactNode } from 'react';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Button, Dialog, FormField } from '@shared/ui';
import { emptyWarehouseForm, warehouseFormSchema, type WarehouseFormValues } from '../schema';
import styles from './WarehouseFormDialog.module.scss';

export interface WarehouseFormDialogProps {
  open: boolean;
  title: ReactNode;
  /** Values to start from (edit) or undefined (create). */
  initialValues?: WarehouseFormValues;
  isPending: boolean;
  /** Server-side field errors (values are i18n keys or plain text), applied to the matching inputs. */
  fieldErrors?: Partial<Record<keyof WarehouseFormValues, string>>;
  /** Server error that belongs to no field, rendered above the form. */
  formError?: ReactNode;
  onSubmit: (values: WarehouseFormValues) => void;
  onClose: () => void;
}

/** Create/edit form in a modal. Presentational: props in, events out. No API calls. */
export function WarehouseFormDialog({ open, title, initialValues, isPending, fieldErrors, formError, onSubmit, onClose }: WarehouseFormDialogProps) {
  const { t } = useTranslation('inventory');
  const formId = useId();
  // Input type = raw form values; output type = parsed values (code upper-cased by the schema).
  const form = useForm<WarehouseFormValues, unknown, WarehouseFormValues>({
    resolver: zodResolver(warehouseFormSchema),
    defaultValues: initialValues ?? emptyWarehouseForm,
  });
  const { reset, setError } = form;

  // A new dialog session (open, or a different warehouse) starts from fresh values.
  useEffect(() => {
    if (open) reset(initialValues ?? emptyWarehouseForm);
  }, [open, initialValues, reset]);

  useEffect(() => {
    for (const [field, message] of Object.entries(fieldErrors ?? {})) {
      if (message && field) setError(field as keyof WarehouseFormValues, { type: 'server', message });
    }
  }, [fieldErrors, setError]);

  const translateError = (message: string) => (message.startsWith('warehouses.') ? t(message) : message);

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
          <FormField<WarehouseFormValues>
            name="code"
            label={t('warehouses.fields.code')}
            hint={t('warehouses.codeHint')}
            required
            dir="ltr"
            autoComplete="off"
            className={styles.code}
            translateError={translateError}
          />
          <FormField<WarehouseFormValues> name="name" label={t('warehouses.fields.name')} required translateError={translateError} />
          <FormField<WarehouseFormValues> name="location" label={t('warehouses.fields.location')} required translateError={translateError} />
        </form>
      </FormProvider>
    </Dialog>
  );
}
