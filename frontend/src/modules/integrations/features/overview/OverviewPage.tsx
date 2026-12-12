import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConnectionTestResultDto } from '@shared/api/generated/integration/model';
import { formatNumber } from '@shared/lib/format';
import { EmptyState, ErrorAlert, LoadError, Skeleton } from '@shared/ui';
import { ActionError } from '../../shared/components/ActionError';
import { useSetConnectionEnabledMutation, useTestConnectionMutation } from '../catalog';
import { useOverviewQuery } from './api/useOverviewQuery';
import { ConnectionCard } from './components/ConnectionCard';
import styles from './OverviewPage.module.scss';

/**
 * `/integrations` (docs/plans/INTEGRATION-PLAN.md §13): a card per connection with health, 24 h calls and failures, async and
 * inbound counts and the Disabled / Circuit open / Not bound badges, refreshed every 10 s while visible.
 */
export function OverviewPage() {
  const { t, i18n } = useTranslation('integrations');
  const overview = useOverviewQuery();
  const toggle = useSetConnectionEnabledMutation();
  const test = useTestConnectionMutation();
  const [tests, setTests] = useState<Record<string, ConnectionTestResultDto>>({});
  const n = (value: number) => formatNumber(value, i18n.language);
  const totals = overview.data?.totals;

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('overview.title')}</h1>
        <p className={styles.subtitle}>{t('overview.subtitle')}</p>
      </header>

      {totals && (
        <dl className={styles.totals} aria-label={t('overview.totalsLabel')}>
          <div>
            <dt>{t('overview.totals.asyncPending')}</dt>
            <dd>{n(totals.asyncPending + totals.asyncWaitingRetry)}</dd>
          </div>
          <div>
            <dt>{t('overview.totals.asyncPaused')}</dt>
            <dd>{n(totals.asyncPaused)}</dd>
          </div>
          <div>
            <dt>{t('overview.totals.asyncFailed')}</dt>
            <dd>{n(totals.asyncFailed)}</dd>
          </div>
          <div>
            <dt>{t('overview.totals.inboundReceived')}</dt>
            <dd>{n(totals.inboundReceived)}</dd>
          </div>
          <div>
            <dt>{t('overview.totals.inboundFailed')}</dt>
            <dd>{n(totals.inboundFailed)}</dd>
          </div>
        </dl>
      )}

      {toggle.isError && <ActionError error={toggle.error} title={t('overview.toggleFailed')} onReload={() => void overview.refetch()} />}
      {test.isError && <ErrorAlert error={test.error} title={t('connection.testFailed')} />}

      {overview.isError ? (
        <LoadError error={overview.error} title={t('overview.loadFailed')} onRetry={() => void overview.refetch()} />
      ) : overview.isPending ? (
        <Skeleton height="10rem" />
      ) : overview.data.connections.length === 0 ? (
        <EmptyState title={t('overview.empty')} />
      ) : (
        <div className={styles.cards}>
          {overview.data.connections.map((connection) => (
            <ConnectionCard
              key={connection.id}
              connection={connection}
              isToggling={toggle.isPending && toggle.variables?.id === connection.id}
              isTesting={test.isPending && test.variables === connection.id}
              testResult={tests[connection.id]}
              onToggle={(enable) => toggle.mutate({ id: connection.id, enable })}
              onTest={() =>
                test.mutate(connection.id, { onSuccess: (result) => setTests((previous) => ({ ...previous, [connection.id]: result })) })
              }
            />
          ))}
        </div>
      )}
    </div>
  );
}
