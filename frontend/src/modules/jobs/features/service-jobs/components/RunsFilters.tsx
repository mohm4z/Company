import { useTranslation } from 'react-i18next';
import type { JobRunState, JobTrigger } from '@shared/api/generated/jobs/model';
import { Button, Field, Input, Select, type SelectOption } from '@shared/ui';
import { RUN_STATES } from '../../../shared/lib/runState';
import { useJobLabels } from '../../../shared/lib/useJobLabels';
import styles from './RunsFilters.module.scss';

export interface RunsFilterValues {
  definition: string;
  states: JobRunState[];
  trigger: JobTrigger | '';
  /** Days `yyyy-mm-dd` in the user's time zone. */
  from: string;
  to: string;
}

export interface RunsFiltersProps {
  values: RunsFilterValues;
  definitionOptions: readonly SelectOption[];
  canClear: boolean;
  onChange: (patch: Partial<RunsFilterValues>) => void;
  onClear: () => void;
}

const TRIGGERS: readonly JobTrigger[] = ['Recurring', 'Manual', 'Scheduled', 'Requested', 'Retry'];

/** Job, states (several), trigger and creation days. Presentational. */
export function RunsFilters({ values, definitionOptions, canClear, onChange, onClear }: RunsFiltersProps) {
  const { t } = useTranslation('jobs');
  const labels = useJobLabels();

  const toggleState = (state: JobRunState) =>
    onChange({ states: values.states.includes(state) ? values.states.filter((s) => s !== state) : [...values.states, state] });

  return (
    <section className={styles.filters} aria-label={t('runs.filters.label')}>
      <div className={styles.grid}>
        <Field label={t('runs.filters.definition')}>
          {(field) => (
            <Select
              {...field}
              options={definitionOptions}
              placeholder={t('runs.filters.allDefinitions')}
              value={values.definition}
              onChange={(event) => onChange({ definition: event.target.value })}
            />
          )}
        </Field>
        <Field label={t('runs.filters.trigger')}>
          {(field) => (
            <Select
              {...field}
              options={TRIGGERS.map((trigger) => ({ value: trigger, label: labels.trigger(trigger) }))}
              placeholder={t('runs.filters.allTriggers')}
              value={values.trigger}
              onChange={(event) => onChange({ trigger: event.target.value as JobTrigger | '' })}
            />
          )}
        </Field>
        <Field label={t('runs.filters.from')}>
          {(field) => (
            <Input {...field} type="date" value={values.from} max={values.to || undefined} onChange={(event) => onChange({ from: event.target.value })} />
          )}
        </Field>
        <Field label={t('runs.filters.to')}>
          {(field) => (
            <Input {...field} type="date" value={values.to} min={values.from || undefined} onChange={(event) => onChange({ to: event.target.value })} />
          )}
        </Field>
      </div>
      <fieldset className={styles.states}>
        <legend className={styles.legend}>{t('runs.filters.states')}</legend>
        {RUN_STATES.map((state) => {
          const checked = values.states.includes(state);
          return (
            <label key={state} className={checked ? `${styles.state} ${styles.checked}` : styles.state}>
              <input type="checkbox" checked={checked} onChange={() => toggleState(state)} />
              <span>{labels.state(state)}</span>
            </label>
          );
        })}
        {canClear && (
          <Button size="sm" variant="ghost" onClick={onClear}>
            {t('runs.filters.clear')}
          </Button>
        )}
      </fieldset>
    </section>
  );
}
