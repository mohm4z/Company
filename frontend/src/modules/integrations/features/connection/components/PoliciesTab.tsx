import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConnectionDto, ConnectionPolicyDto, ConnectionPolicyRequest } from '@shared/api/generated/integration/model';
import { Badge, Button, DataTable, Dialog, Field, Input, type Column } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { allows } from '../../../shared/lib/requests';
import { useSetPolicyMutation } from '../api/useConnectionMutations';
import styles from './Tabs.module.scss';

/** Number fields of a policy, in form order, with the API's limits (ConnectionPolicyRequest). */
const NUMBER_FIELDS = [
  ['timeoutMs', 100, 120_000],
  ['maxAttempts', 1, 20],
  ['retryInitialDelayMs', 1000, 3_600_000],
  ['retryMaxDelayMs', 1000, 86_400_000],
  ['breakerFailureRatioPercent', 1, 100],
  ['breakerMinimumThroughput', 2, 10_000],
  ['breakerBreakSeconds', 1, 3600],
  ['concurrencyLimit', 1, 10_000],
  ['rateLimitPerSecond', 0, 100_000],
] as const satisfies readonly (readonly [keyof ConnectionPolicyRequest, number, number])[];

type NumberField = (typeof NUMBER_FIELDS)[number][0];

/** Retry, timeout, circuit breaker and limits per operation; "default" when the connector's defaults apply. */
export function PoliciesTab({ connection, onReload }: { connection: ConnectionDto; onReload: () => void }) {
  const { t } = useTranslation('integrations');
  const [editing, setEditing] = useState<ConnectionPolicyDto | null>(null);
  const canEdit = allows(connection, 'editPolicies');

  const columns: Column<ConnectionPolicyDto>[] = [
    {
      key: 'operation',
      header: t('policies.fields.operation'),
      cell: (p) => (
        <span>
          <bdi dir="ltr" className={styles.code}>
            {p.operationId}
          </bdi>{' '}
          {p.isDefault && <Badge>{t('policies.default')}</Badge>}
        </span>
      ),
    },
    { key: 'mode', header: t('policies.fields.mode'), cell: (p) => t(`mode.${p.mode}`, p.mode) },
    { key: 'timeout', header: t('policies.fields.timeoutMs'), cell: (p) => p.timeoutMs },
    { key: 'attempts', header: t('policies.fields.maxAttempts'), cell: (p) => p.maxAttempts },
    { key: 'breaker', header: t('policies.breaker'), cell: (p) => `${p.breakerFailureRatioPercent}% / ${p.breakerMinimumThroughput} / ${p.breakerBreakSeconds}s` },
    { key: 'limits', header: t('policies.limits'), cell: (p) => `${p.concurrencyLimit} / ${p.rateLimitPerSecond || '∞'}` },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (p) =>
        canEdit && (
          <Button size="sm" onClick={() => setEditing(p)} aria-label={`${t('policies.edit')} ${p.operationId}`}>
            {t('policies.edit')}
          </Button>
        ),
    },
  ];

  return (
    <div className={styles.panel}>
      <DataTable columns={columns} rows={connection.policies} getRowId={(p) => p.operationId} caption={t('connection.tabs.policies')} />
      {editing && <PolicyDialog connection={connection} policy={editing} onClose={() => setEditing(null)} onReload={onReload} />}
    </div>
  );
}

function PolicyDialog({ connection, policy, onClose, onReload }: { connection: ConnectionDto; policy: ConnectionPolicyDto; onClose: () => void; onReload: () => void }) {
  const { t } = useTranslation('integrations');
  const [values, setValues] = useState<Record<NumberField, string>>(
    () => Object.fromEntries(NUMBER_FIELDS.map(([name]) => [name, String(policy[name])])) as Record<NumberField, string>,
  );
  const [ordered, setOrdered] = useState(policy.ordered);
  const [invalid, setInvalid] = useState<NumberField[]>([]);
  const save = useSetPolicyMutation(connection.id);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    const wrong = NUMBER_FIELDS.filter(([name, min, max]) => {
      const n = Number(values[name]);
      return values[name].trim() === '' || !Number.isInteger(n) || n < min || n > max;
    }).map(([name]) => name);
    setInvalid(wrong);
    if (wrong.length > 0) return;
    const request = { ...Object.fromEntries(NUMBER_FIELDS.map(([name]) => [name, Number(values[name])])), ordered } as ConnectionPolicyRequest;
    save.mutate({ version: connection.version, operationId: policy.operationId, policy: request }, { onSuccess: onClose });
  };

  return (
    <Dialog
      open
      onClose={onClose}
      size="wide"
      title={t('policies.dialogTitle', { operation: policy.operationId })}
      footer={
        <>
          <Button onClick={onClose}>{t('common:actions.cancel')}</Button>
          <Button type="submit" form="policy-form" variant="primary" isLoading={save.isPending}>
            {t('common:actions.save')}
          </Button>
        </>
      }
    >
      <form id="policy-form" className={styles.panel} onSubmit={submit} noValidate>
        <div className={styles.grid}>
          {NUMBER_FIELDS.map(([name, min, max]) => (
            <Field key={name} label={t(`policies.fields.${name}`)} error={invalid.includes(name) ? t('validation.range', { min, max }) : undefined}>
              {(props) => (
                <Input
                  {...props}
                  type="number"
                  dir="ltr"
                  min={min}
                  max={max}
                  value={values[name]}
                  onChange={(e) => setValues((previous) => ({ ...previous, [name]: e.target.value }))}
                />
              )}
            </Field>
          ))}
        </div>
        {policy.mode === 'Async' && (
          <label className={styles.check}>
            <input type="checkbox" checked={ordered} onChange={(e) => setOrdered(e.target.checked)} />
            {t('policies.fields.ordered')}
          </label>
        )}
        {save.isError && <ActionError error={save.error} title={t('policies.saveFailed')} onReload={onReload} />}
      </form>
    </Dialog>
  );
}
