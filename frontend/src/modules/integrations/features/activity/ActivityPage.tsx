import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { CallDirection, CallOutcome } from '@shared/api/generated/integration/model';
import { useDebounce } from '@shared/hooks/useDebounce';
import { Button, EmptyState, LoadError } from '@shared/ui';
import { useUrlFilters } from '../../shared/lib/useUrlFilters';
import { useConnectionsQuery } from '../catalog';
import { useCallsQuery } from './api/useCallsApi';
import { CallDetailsDialog } from './components/CallDetailsDialog';
import { CallsFilters } from './components/CallsFilters';
import { CallsTable } from './components/CallsTable';
import styles from './ActivityPage.module.scss';

const FILTER_KEYS = ['connectionId', 'direction', 'outcome', 'operation', 'caller', 'correlationId'] as const;

/** `/integrations/activity`: the calls log of every connection, filters in the URL, details with masked bodies. */
export function ActivityPage() {
  const { t } = useTranslation('integrations');
  const { values, update, clear, isFiltered } = useUrlFilters(FILTER_KEYS);
  const [opened, setOpened] = useState<string | null>(null);
  const operation = useDebounce(values.operation, 300);
  const caller = useDebounce(values.caller, 300);
  const correlationId = useDebounce(values.correlationId, 300);
  const connections = useConnectionsQuery();

  const query = useCallsQuery({
    connectionId: values.connectionId || undefined,
    direction: (values.direction || undefined) as CallDirection | undefined,
    outcome: (values.outcome || undefined) as CallOutcome | undefined,
    operation: operation || undefined,
    caller: caller || undefined,
    correlationId: correlationId || undefined,
  });
  const calls = useMemo(() => query.data?.pages.flatMap((page) => page.items), [query.data]);

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('calls.title')}</h1>
        <p className={styles.subtitle}>{t('calls.subtitle')}</p>
      </header>
      <CallsFilters
        values={values}
        connectionOptions={(connections.data ?? []).map((c) => ({ value: c.id, label: c.name }))}
        canClear={isFiltered}
        onChange={update}
        onClear={clear}
      />
      {query.isError ? (
        <LoadError error={query.error} title={t('calls.loadFailed')} onRetry={() => void query.refetch()} />
      ) : (
        <>
          <CallsTable calls={calls} isLoading={query.isPending} empty={<EmptyState title={t('calls.empty')} />} onOpen={(c) => setOpened(c.callId)} />
          {query.hasNextPage && (
            <div className={styles.more}>
              <Button isLoading={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
                {t('common.loadMore')}
              </Button>
            </div>
          )}
        </>
      )}
      <CallDetailsDialog callId={opened} onClose={() => setOpened(null)} />
    </div>
  );
}
