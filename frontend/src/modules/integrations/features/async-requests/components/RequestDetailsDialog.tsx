import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDateTime } from '@shared/lib/format';
import { Button, Dialog, LoadError, Skeleton } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { OutcomeBadge, RequestStateBadge } from '../../../shared/components/Badges';
import { CopyValue } from '../../../shared/components/CopyValue';
import { Facts } from '../../../shared/components/Facts';
import { Payload } from '../../../shared/components/Payload';
import { allows } from '../../../shared/lib/requests';
import { useAsyncRequestQuery, useRequestActionMutation } from '../api/useAsyncRequestsApi';
import styles from './RequestDetailsDialog.module.scss';

/** One async request: state, attempts (each a call), last error id, payload and result; Replay / Cancel from `actions`. */
export function RequestDetailsDialog({ requestId, onClose }: { requestId: string | null; onClose: () => void }) {
  const { t, i18n } = useTranslation('integrations');
  const query = useAsyncRequestQuery(requestId);
  const action = useRequestActionMutation();
  const r = query.data?.request;
  const when = (value: string | null | undefined) => (value ? formatDateTime(value, i18n.language) : null);

  const footer = r && (
    <>
      {allows(r, 'cancel') && (
        <Button variant="danger" isLoading={action.isPending && action.variables?.action === 'cancel'} onClick={() => action.mutate({ id: r.requestId, action: 'cancel' })}>
          {t('requests.cancel')}
        </Button>
      )}
      {allows(r, 'replay') && (
        <Button variant="primary" isLoading={action.isPending && action.variables?.action === 'replay'} onClick={() => action.mutate({ id: r.requestId, action: 'replay' })}>
          {t('requests.replay')}
        </Button>
      )}
    </>
  );

  return (
    <Dialog open={!!requestId} onClose={onClose} title={t('requests.detailsTitle')} size="wide" footer={footer}>
      {query.isError ? (
        <LoadError error={query.error} title={t('requests.detailsLoadFailed')} onRetry={() => void query.refetch()} />
      ) : !r || !query.data ? (
        <Skeleton height="8rem" />
      ) : (
        <div className={styles.details}>
          {action.isError && <ActionError error={action.error} title={t('requests.actionFailed')} onReload={() => void query.refetch()} />}
          <Facts
            items={[
              [t('requests.fields.state'), <RequestStateBadge key="s" state={r.state} />],
              [t('requests.fields.operation'), <bdi key="o" dir="ltr">{r.operationId}</bdi>],
              [t('requests.fields.caller'), r.caller],
              [t('requests.fields.connection'), r.connectionId],
              [t('requests.fields.attempts'), r.attempts],
              [t('requests.fields.nextAttempt'), when(r.nextAttemptAtUtc)],
              [t('requests.fields.created'), when(r.createdAtUtc)],
              [t('requests.fields.completed'), when(r.completedAtUtc)],
              [t('requests.fields.lastOutcome'), r.lastOutcome && <OutcomeBadge key="lo" outcome={r.lastOutcome} />],
              [t('requests.fields.rejectionCode'), r.rejectionCode],
              [t('calls.fields.errorId'), r.lastErrorId && <CopyValue key="e" value={r.lastErrorId} label={t('common.copyErrorId')} />],
              [t('requests.fields.requestId'), <CopyValue key="r" value={r.requestId} label={t('requests.copyRequestId')} />],
              [
                t('calls.fields.correlationId'),
                r.correlationId && (
                  <Link key="c" to={`/integrations/activity?correlationId=${encodeURIComponent(r.correlationId)}`}>
                    <bdi dir="ltr">{r.correlationId}</bdi>
                  </Link>
                ),
              ],
            ]}
          />
          {r.lastDetail && <p className={styles.detail}>{r.lastDetail}</p>}
          <section aria-labelledby="attempts-title" className={styles.details}>
            <h3 id="attempts-title" className={styles.h3}>
              {t('requests.attemptsTitle')}
            </h3>
            {query.data.attemptCalls.length === 0 ? (
              <p className={styles.detail}>{t('requests.noAttempts')}</p>
            ) : (
              <ol className={styles.attempts}>
                {query.data.attemptCalls.map((c) => (
                  <li key={c.callId}>
                    {formatDateTime(c.atUtc, i18n.language)} <OutcomeBadge outcome={c.outcome} /> {t('common.durationMs', { value: c.durationMs })}
                    {c.errorId && <CopyValue value={c.errorId} label={t('common.copyErrorId')} />}
                  </li>
                ))}
              </ol>
            )}
          </section>
          <Payload title={t('requests.payload')} value={query.data.payload} visible={query.data.payloadsVisible} />
          <Payload title={t('requests.result')} value={query.data.result} visible={query.data.payloadsVisible} />
        </div>
      )}
    </Dialog>
  );
}
