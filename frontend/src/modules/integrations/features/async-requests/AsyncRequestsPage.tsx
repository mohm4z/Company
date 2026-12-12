import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { AsyncRequestDto, AsyncRequestState } from '@shared/api/generated/integration/model';
import { useDebounce } from '@shared/hooks/useDebounce';
import { formatDateTime } from '@shared/lib/format';
import { Button, DataTable, EmptyState, Field, Input, LoadError, Select, type Column } from '@shared/ui';
import { ActionError } from '../../shared/components/ActionError';
import { RequestStateBadge } from '../../shared/components/Badges';
import { allows } from '../../shared/lib/requests';
import { useUrlFilters } from '../../shared/lib/useUrlFilters';
import { useAsyncRequestsQuery, useRequestActionMutation } from './api/useAsyncRequestsApi';
import { RequestDetailsDialog } from './components/RequestDetailsDialog';
import styles from './AsyncRequestsPage.module.scss';

const STATES: AsyncRequestState[] = ['Pending', 'WaitingRetry', 'Paused', 'Succeeded', 'Failed', 'Cancelled'];
const FILTER_KEYS = ['state', 'operation', 'caller', 'correlationId'] as const;

/** `/integrations/requests` (docs/plans/INTEGRATION-PLAN.md §13): the async queue with Replay / Cancel per row from `actions`. */
export function AsyncRequestsPage() {
  const { t, i18n } = useTranslation('integrations');
  const { values, update, clear, isFiltered } = useUrlFilters(FILTER_KEYS);
  const operation = useDebounce(values.operation, 300);
  const caller = useDebounce(values.caller, 300);
  const correlationId = useDebounce(values.correlationId, 300);
  const [opened, setOpened] = useState<string | null>(null);
  const action = useRequestActionMutation();
  const query = useAsyncRequestsQuery({
    state: (values.state || undefined) as AsyncRequestState | undefined,
    operation: operation || undefined,
    caller: caller || undefined,
    correlationId: correlationId || undefined,
  });
  const rows = useMemo(() => query.data?.pages.flatMap((page) => page.items), [query.data]);
  const busy = (r: AsyncRequestDto, name: 'replay' | 'cancel') => action.isPending && action.variables?.id === r.requestId && action.variables.action === name;

  const columns: Column<AsyncRequestDto>[] = [
    { key: 'created', header: t('requests.fields.created'), cell: (r) => formatDateTime(r.createdAtUtc, i18n.language) },
    { key: 'operation', header: t('requests.fields.operation'), cell: (r) => <bdi dir="ltr" className={styles.code}>{r.operationId}</bdi> },
    { key: 'caller', header: t('requests.fields.caller'), cell: (r) => r.caller },
    { key: 'state', header: t('requests.fields.state'), cell: (r) => <RequestStateBadge state={r.state} /> },
    { key: 'attempts', header: t('requests.fields.attempts'), align: 'end', cell: (r) => r.attempts },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (r) => (
        <span className={styles.rowActions}>
          <Button size="sm" variant="ghost" onClick={() => setOpened(r.requestId)} aria-label={`${t('common.details')} ${r.operationId} ${r.requestId}`}>
            {t('common.details')}
          </Button>
          {allows(r, 'replay') && (
            <Button size="sm" isLoading={busy(r, 'replay')} onClick={() => action.mutate({ id: r.requestId, action: 'replay' })} aria-label={`${t('requests.replay')} ${r.requestId}`}>
              {t('requests.replay')}
            </Button>
          )}
          {allows(r, 'cancel') && (
            <Button size="sm" variant="danger" isLoading={busy(r, 'cancel')} onClick={() => action.mutate({ id: r.requestId, action: 'cancel' })} aria-label={`${t('requests.cancel')} ${r.requestId}`}>
              {t('requests.cancel')}
            </Button>
          )}
        </span>
      ),
    },
  ];

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('requests.title')}</h1>
        <p className={styles.subtitle}>{t('requests.subtitle')}</p>
      </header>
      <form className={styles.filters} role="search" aria-label={t('requests.filtersLabel')} onSubmit={(e) => e.preventDefault()}>
        <Field label={t('requests.fields.state')}>
          {(props) => (
            <Select
              {...props}
              options={STATES.map((s) => ({ value: s, label: t(`requestState.${s}`) }))}
              placeholder={t('common.all')}
              value={values.state}
              onChange={(e) => update({ state: e.target.value })}
            />
          )}
        </Field>
        <Field label={t('requests.fields.operation')}>
          {(props) => <Input {...props} dir="ltr" value={values.operation} onChange={(e) => update({ operation: e.target.value.trim() })} />}
        </Field>
        <Field label={t('requests.fields.caller')}>
          {(props) => <Input {...props} dir="ltr" value={values.caller} onChange={(e) => update({ caller: e.target.value.trim() })} />}
        </Field>
        <Field label={t('calls.fields.correlationId')}>
          {(props) => <Input {...props} dir="ltr" value={values.correlationId} onChange={(e) => update({ correlationId: e.target.value.trim() })} />}
        </Field>
        {isFiltered && (
          <Button size="sm" variant="ghost" onClick={clear}>
            {t('common.clearFilters')}
          </Button>
        )}
      </form>
      {action.isError && <ActionError error={action.error} title={t('requests.actionFailed')} onReload={() => void query.refetch()} />}
      {query.isError ? (
        <LoadError error={query.error} title={t('requests.loadFailed')} onRetry={() => void query.refetch()} />
      ) : (
        <>
          <DataTable columns={columns} rows={rows} getRowId={(r) => r.requestId} isLoading={query.isPending} empty={<EmptyState title={t('requests.empty')} />} caption={t('requests.title')} />
          {query.hasNextPage && (
            <div className={styles.more}>
              <Button isLoading={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
                {t('common.loadMore')}
              </Button>
            </div>
          )}
        </>
      )}
      <RequestDetailsDialog requestId={opened} onClose={() => setOpened(null)} />
    </div>
  );
}
