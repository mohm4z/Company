import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Button, EmptyState, LoadError } from '@shared/ui';
import { useCallsQuery } from '../api/useCallsApi';
import { CallDetailsDialog } from './CallDetailsDialog';
import { CallsTable } from './CallsTable';
import styles from './ConnectionActivity.module.scss';

/** The Activity tab of a connection: its calls, newest first, with the same details panel as the calls log. */
export function ConnectionActivity({ connectionId }: { connectionId: string }) {
  const { t } = useTranslation('integrations');
  const query = useCallsQuery({ connectionId });
  const [opened, setOpened] = useState<string | null>(null);
  const calls = useMemo(() => query.data?.pages.flatMap((page) => page.items), [query.data]);

  return (
    <div className={styles.activity}>
      <Link className={styles.link} to={`/integrations/activity?connectionId=${encodeURIComponent(connectionId)}`}>
        {t('connection.openActivity')}
      </Link>
      {query.isError ? (
        <LoadError error={query.error} title={t('calls.loadFailed')} onRetry={() => void query.refetch()} />
      ) : (
        <CallsTable calls={calls} isLoading={query.isPending} empty={<EmptyState title={t('calls.empty')} />} onOpen={(c) => setOpened(c.callId)} hideConnection />
      )}
      {query.hasNextPage && (
        <Button isLoading={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
          {t('common.loadMore')}
        </Button>
      )}
      <CallDetailsDialog callId={opened} onClose={() => setOpened(null)} />
    </div>
  );
}
