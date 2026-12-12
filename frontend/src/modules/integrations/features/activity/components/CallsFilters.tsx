import { useTranslation } from 'react-i18next';
import { Button, Field, Input, Select, type SelectOption } from '@shared/ui';
import styles from './CallsFilters.module.scss';

export type CallFilterKey = 'connectionId' | 'direction' | 'outcome' | 'operation' | 'caller' | 'correlationId';

export interface CallsFiltersProps {
  values: Record<CallFilterKey, string>;
  connectionOptions: readonly SelectOption[];
  canClear: boolean;
  onChange: (patch: Partial<Record<CallFilterKey, string>>) => void;
  onClear: () => void;
}

const DIRECTIONS = ['Sync', 'AsyncAttempt', 'InboundEvent', 'InboundQuery', 'Test'];
const OUTCOMES = ['Success', 'Rejected', 'Invalid', 'Disabled', 'NotConfigured', 'Unavailable', 'Timeout', 'Forbidden'];

/** Filters of the calls log; the values live in the URL. */
export function CallsFilters({ values, connectionOptions, canClear, onChange, onClear }: CallsFiltersProps) {
  const { t } = useTranslation('integrations');
  const all = t('common.all');
  return (
    <form className={styles.filters} role="search" aria-label={t('calls.filtersLabel')} onSubmit={(event) => event.preventDefault()}>
      <div className={styles.grid}>
        <Field label={t('calls.fields.connection')}>
          {(props) => (
            <Select {...props} options={connectionOptions} placeholder={all} value={values.connectionId} onChange={(e) => onChange({ connectionId: e.target.value })} />
          )}
        </Field>
        <Field label={t('calls.fields.direction')}>
          {(props) => (
            <Select
              {...props}
              options={DIRECTIONS.map((d) => ({ value: d, label: t(`direction.${d}`) }))}
              placeholder={all}
              value={values.direction}
              onChange={(e) => onChange({ direction: e.target.value })}
            />
          )}
        </Field>
        <Field label={t('calls.fields.outcome')}>
          {(props) => (
            <Select
              {...props}
              options={OUTCOMES.map((o) => ({ value: o, label: t(`outcome.${o}`) }))}
              placeholder={all}
              value={values.outcome}
              onChange={(e) => onChange({ outcome: e.target.value })}
            />
          )}
        </Field>
        <Field label={t('calls.fields.operation')}>
          {(props) => <Input {...props} dir="ltr" value={values.operation} onChange={(e) => onChange({ operation: e.target.value.trim() })} />}
        </Field>
        <Field label={t('calls.fields.caller')}>
          {(props) => <Input {...props} dir="ltr" value={values.caller} onChange={(e) => onChange({ caller: e.target.value.trim() })} />}
        </Field>
        <Field label={t('calls.fields.correlationId')}>
          {(props) => <Input {...props} dir="ltr" value={values.correlationId} onChange={(e) => onChange({ correlationId: e.target.value.trim() })} />}
        </Field>
      </div>
      {canClear && (
        <div className={styles.footer}>
          <Button size="sm" variant="ghost" onClick={onClear}>
            {t('common.clearFilters')}
          </Button>
        </div>
      )}
    </form>
  );
}
