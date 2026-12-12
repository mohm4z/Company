import { useEffect, useId, useMemo, type ReactNode } from 'react';
import { get, useForm, type FieldErrors, type Resolver } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import type { JobDefinitionDto, JobInputFieldDto } from '@shared/api/generated/jobs/model';
import { formatNumber } from '@shared/lib/format';
import { Button, Dialog, Field, Input, Select, Textarea } from '@shared/ui';
import { useJobLabels } from '../../../shared/lib/useJobLabels';
import {
  defaultRunFormValues,
  humanizeFieldName,
  isBooleanField,
  isJsonField,
  validateRunForm,
  type RunFormError,
  type RunFormValues,
  type RunMode,
} from '../runInput';
import styles from './RunJobDialog.module.scss';

export interface RunJobDialogProps {
  /** The definition to run; null closes the dialog. */
  definition: JobDefinitionDto | null;
  mode: RunMode;
  isPending: boolean;
  /** The worker's field errors (`input.<name>`, `runAt`), shown on those inputs. */
  serverErrors?: Record<string, string>;
  /** A failure that belongs to no field, shown above the form. */
  formError?: ReactNode;
  onSubmit: (values: RunFormValues) => void;
  onClose: () => void;
}

/**
 * "Run now" / "Run at…": one input per input field of the definition (number, text, choice, yes/no, date, JSON), with
 * its default, required mark and range; checked in the browser with the worker's rules before sending.
 * Presentational: props in, events out.
 */
export function RunJobDialog({ definition, mode, isPending, serverErrors, formError, onSubmit, onClose }: RunJobDialogProps) {
  const { t } = useTranslation('jobs');
  const labels = useJobLabels();
  const formId = useId();
  const fields = useMemo(() => definition?.inputFields ?? [], [definition]);

  const message = (error: RunFormError) => t(`runForm.errors.${error.key}`, error.values ?? {});
  const resolver: Resolver<RunFormValues> = (values) => {
    const errors = validateRunForm(fields, values, mode);
    const entries = Object.entries(errors);
    if (entries.length === 0) return { values, errors: {} };
    const nested: FieldErrors<RunFormValues> = {};
    for (const [path, error] of entries) {
      const fieldError = { type: error.key, message: message(error) };
      if (path === 'runAt') nested.runAt = fieldError;
      else (nested.input ??= {})[path.slice('input.'.length)] = fieldError;
    }
    return { values: {}, errors: nested };
  };

  const form = useForm<RunFormValues>({ resolver, defaultValues: defaultRunFormValues(fields) });
  const { reset, setError, register, formState } = form;

  // Each opening starts from the definition's defaults.
  useEffect(() => {
    if (definition) reset(defaultRunFormValues(fields));
  }, [definition, fields, mode, reset]);

  useEffect(() => {
    for (const [path, text] of Object.entries(serverErrors ?? {})) {
      if (path === 'runAt') setError('runAt', { type: 'server', message: text });
      else if (path.startsWith('input.')) setError(`input.${path.slice('input.'.length)}`, { type: 'server', message: text });
    }
  }, [serverErrors, setError]);

  const errorOf = (path: string) => (get(formState.errors, path) as { message?: string } | undefined)?.message;

  const fieldLabel = (field: JobInputFieldDto) => t(`inputFields.${field.name}`, { defaultValue: humanizeFieldName(field.name) });

  const hintOf = (field: JobInputFieldDto) => {
    const parts: string[] = [];
    const n = (value: number) => formatNumber(value, labels.arabic ? 'ar' : 'en');
    if (field.minimum !== null && field.maximum !== null) parts.push(t('runForm.hints.between', { min: n(field.minimum), max: n(field.maximum) }));
    else if (field.minimum !== null) parts.push(t('runForm.hints.atLeast', { min: n(field.minimum) }));
    else if (field.maximum !== null) parts.push(t('runForm.hints.atMost', { max: n(field.maximum) }));
    if (field.maxLength !== null) parts.push(t('runForm.hints.maxLength', { max: field.maxLength }));
    if (field.default !== null && field.default !== undefined && !isBooleanField(field) && !isJsonField(field)) {
      parts.push(t('runForm.hints.default', { value: String(field.default) }));
    }
    if (isJsonField(field)) parts.push(t('runForm.hints.json'));
    return parts.length > 0 ? parts.join(' · ') : undefined;
  };

  const renderField = (field: JobInputFieldDto) => {
    const path = `input.${field.name}` as const;
    const error = errorOf(path);
    if (isBooleanField(field)) {
      return (
        <div key={field.name} className={styles.checkbox}>
          <label>
            <input type="checkbox" {...register(path)} aria-invalid={Boolean(error) || undefined} />
            <span>{fieldLabel(field)}</span>
          </label>
          {error && (
            <p className={styles.error} role="alert">
              {error}
            </p>
          )}
        </div>
      );
    }
    return (
      <Field key={field.name} label={fieldLabel(field)} required={field.required} hint={hintOf(field)} error={error}>
        {({ invalid, ...aria }) => {
          if (field.allowedValues?.length) {
            return (
              <Select
                {...aria}
                invalid={invalid}
                options={field.allowedValues.map((value) => ({ value, label: value }))}
                placeholder={field.required ? undefined : t('runForm.defaultChoice')}
                {...register(path)}
              />
            );
          }
          if (isJsonField(field)) return <Textarea {...aria} invalid={invalid} dir="ltr" rows={4} {...register(path)} />;
          const numeric = field.type === 'integer' || field.type === 'number';
          const type = numeric ? 'number' : field.format === 'date-time' ? 'datetime-local' : field.format === 'date' ? 'date' : 'text';
          return (
            <Input
              {...aria}
              invalid={invalid}
              type={type}
              dir={numeric || field.format ? 'ltr' : undefined}
              inputMode={field.type === 'integer' ? 'numeric' : undefined}
              step={field.type === 'integer' ? 1 : numeric ? 'any' : undefined}
              min={field.minimum ?? undefined}
              max={field.maximum ?? undefined}
              maxLength={field.maxLength ?? undefined}
              {...register(path)}
            />
          );
        }}
      </Field>
    );
  };

  const name = definition ? labels.name(definition) : '';

  return (
    <Dialog
      open={definition !== null}
      onClose={() => !isPending && onClose()}
      title={mode === 'at' ? t('runForm.titleAt', { name }) : t('runForm.titleNow', { name })}
      footer={
        <>
          <Button onClick={onClose} disabled={isPending}>
            {t('common:actions.cancel')}
          </Button>
          <Button type="submit" form={formId} variant="primary" isLoading={isPending}>
            {mode === 'at' ? t('runForm.submitAt') : t('runForm.submitNow')}
          </Button>
        </>
      }
    >
      {formError}
      <form id={formId} className={styles.form} noValidate onSubmit={form.handleSubmit(onSubmit)}>
        {fields.length === 0 && <p className={styles.muted}>{t('runForm.noInput')}</p>}
        {fields.map(renderField)}
        {mode === 'at' && (
          <Field label={t('runForm.runAt')} required hint={t('runForm.runAtHint')} error={errorOf('runAt')}>
            {({ invalid, ...aria }) => <Input {...aria} invalid={invalid} type="datetime-local" dir="ltr" {...register('runAt')} />}
          </Field>
        )}
      </form>
    </Dialog>
  );
}
