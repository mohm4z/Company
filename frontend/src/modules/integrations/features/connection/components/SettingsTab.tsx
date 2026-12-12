import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { CallLogLevel, ConnectionDto } from '@shared/api/generated/integration/model';
import { fieldErrorsFor, isApiError } from '@shared/api/problemDetails';
import { Alert, Button, Field, Input, Select, Textarea } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { allows } from '../../../shared/lib/requests';
import { useUpdateSettingsMutation } from '../api/useConnectionMutations';
import { fieldsOf, fromText, toText, type FieldError, type SchemaField } from '../lib/schemaForm';
import styles from './Tabs.module.scss';

export interface SettingsTabProps {
  connection: ConnectionDto;
  /** The connector's settings schema (JSON Schema), from GET /integration/connectors. */
  schema: unknown;
  onReload: () => void;
  /** After a save: the form is mounted again with the new version, so the page says "saved". */
  onSaved: () => void;
}

const LOG_LEVELS: CallLogLevel[] = ['None', 'Metadata', 'Masked'];

/** Settings form built from the connector's JSON Schema, plus the display name and the calls log level. */
export function SettingsTab({ connection, schema, onReload, onSaved }: SettingsTabProps) {
  const { t, i18n } = useTranslation('integrations');
  const fields = fieldsOf(schema);
  const current = (connection.settings ?? {}) as Record<string, unknown>;
  const [name, setName] = useState(connection.name);
  const [logLevel, setLogLevel] = useState<CallLogLevel>(connection.logLevel);
  const [texts, setTexts] = useState<Record<string, string>>(() => Object.fromEntries(fields.map((f) => [f.name, toText(f, current[f.name])])));
  const [errors, setErrors] = useState<Record<string, FieldError>>({});
  const save = useUpdateSettingsMutation(connection.id);
  const editable = allows(connection, 'editSettings');

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const settings: Record<string, unknown> = {};
    const found: Record<string, FieldError> = {};
    for (const field of fields) {
      const result = fromText(field, texts[field.name] ?? '');
      if ('error' in result) found[field.name] = result.error;
      else if (result.value !== undefined) settings[field.name] = result.value;
    }
    setErrors(found);
    if (Object.keys(found).length > 0 || !name.trim()) return;
    // The form is mounted again with the new version before a per-call onSuccess would run: use the promise.
    save
      .mutateAsync({ version: connection.version, name: name.trim(), logLevel, settings })
      .then(onSaved)
      .catch(() => undefined);
  };

  // A refused save (400): each error in the catalog's words, on its setting (`settings.<name>`) when the form shows it,
  // the others listed above the save button.
  const refused = isApiError(save.error) && save.error.status === 400 ? (fieldErrorsFor(save.error, i18n.language) ?? {}) : {};
  const settingError = (name: string) => refused[`settings.${name}`];
  const shownOnSettings = new Set(fields.map((f) => `settings.${f.name}`).filter((key) => key in refused));
  const serverErrors = [...new Set(Object.entries(refused).filter(([key]) => !shownOnSettings.has(key)).map(([, message]) => message))];
  const refusedSave = Object.keys(refused).length > 0;

  return (
    <form className={styles.form} onSubmit={submit} aria-label={t('connection.tabs.settings')} noValidate>
      {!editable && <p className={styles.note}>{t('connection.readOnly')}</p>}
      <Field label={t('connection.fields.name')} required error={!name.trim() ? t('validation.required') : undefined}>
        {(props) => <Input {...props} value={name} disabled={!editable} onChange={(e) => setName(e.target.value)} />}
      </Field>
      <Field label={t('connection.fields.logLevel')} hint={t('connection.logLevelHint')}>
        {(props) => (
          <Select
            {...props}
            options={LOG_LEVELS.map((level) => ({ value: level, label: t(`logLevel.${level}`) }))}
            value={logLevel}
            disabled={!editable}
            onChange={(e) => setLogLevel(e.target.value as CallLogLevel)}
          />
        )}
      </Field>
      {fields.map((field) => (
        <SchemaInput
          key={field.name}
          field={field}
          text={texts[field.name] ?? ''}
          error={
            errors[field.name]
              ? t(`validation.${errors[field.name]}`, { min: field.minLength ?? field.minimum, max: field.maxLength ?? field.maximum })
              : settingError(field.name)
          }
          disabled={!editable}
          onChange={(text) => setTexts((previous) => ({ ...previous, [field.name]: text }))}
        />
      ))}
      {serverErrors.length > 0 && (
        <Alert tone="danger" title={t('connection.settingsRefused')}>
          <ul>
            {serverErrors.map((message) => (
              <li key={message}>{message}</li>
            ))}
          </ul>
        </Alert>
      )}
      {save.isError && !refusedSave && <ActionError error={save.error} title={t('connection.saveFailed')} onReload={onReload} />}
      {editable && (
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isLoading={save.isPending}>
            {t('common:actions.save')}
          </Button>
        </div>
      )}
    </form>
  );
}

interface SchemaInputProps {
  field: SchemaField;
  text: string;
  error?: string;
  disabled: boolean;
  onChange: (text: string) => void;
}

function SchemaInput({ field, text, error, disabled, onChange }: SchemaInputProps) {
  const { t } = useTranslation('integrations');
  const label = <bdi dir="ltr">{field.name}</bdi>;
  if (field.kind === 'boolean') {
    return (
      <label className={styles.check}>
        <input type="checkbox" checked={text === 'true'} disabled={disabled} onChange={(e) => onChange(String(e.target.checked))} />
        {label}
        {field.description && <span className={styles.note}>{field.description}</span>}
      </label>
    );
  }
  return (
    <Field label={label} required={field.required} hint={field.description} error={error}>
      {(props) =>
        field.kind === 'enum' ? (
          <Select
            {...props}
            options={(field.options ?? []).map((o) => ({ value: o, label: o }))}
            placeholder={field.required ? undefined : t('common.none')}
            value={text}
            disabled={disabled}
            onChange={(e) => onChange(e.target.value)}
          />
        ) : field.kind === 'json' ? (
          <Textarea {...props} dir="ltr" rows={4} value={text} disabled={disabled} onChange={(e) => onChange(e.target.value)} />
        ) : (
          <Input
            {...props}
            dir="ltr"
            type={field.kind === 'url' ? 'url' : field.kind === 'integer' || field.kind === 'number' ? 'number' : 'text'}
            value={text}
            disabled={disabled}
            onChange={(e) => onChange(e.target.value)}
          />
        )
      }
    </Field>
  );
}
