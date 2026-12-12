import { useTranslation } from 'react-i18next';
import { formatDateTime } from '@shared/lib/format';
import { Button, Dialog, LoadError, Skeleton } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { InboundStateBadge } from '../../../shared/components/Badges';
import { CopyValue } from '../../../shared/components/CopyValue';
import { Facts } from '../../../shared/components/Facts';
import { Payload } from '../../../shared/components/Payload';
import { allows } from '../../../shared/lib/requests';
import { useInboundMessageQuery, useReplayInboundMutation } from '../api/useInboundApi';
import styles from './InboundDetailsDialog.module.scss';

/** One received webhook: state, attempts, error id, trace id, masked body; Replay from `actions`. */
export function InboundDetailsDialog({ receiptId, onClose }: { receiptId: string | null; onClose: () => void }) {
  const { t, i18n } = useTranslation('integrations');
  const query = useInboundMessageQuery(receiptId);
  const replay = useReplayInboundMutation();
  const m = query.data?.message;
  const when = (value: string | null | undefined) => (value ? formatDateTime(value, i18n.language) : null);

  return (
    <Dialog
      open={!!receiptId}
      onClose={onClose}
      title={t('inbound.detailsTitle')}
      size="wide"
      footer={
        m &&
        allows(m, 'replay') && (
          <Button variant="primary" isLoading={replay.isPending} onClick={() => replay.mutate(m.receiptId)}>
            {t('inbound.replay')}
          </Button>
        )
      }
    >
      {query.isError ? (
        <LoadError error={query.error} title={t('inbound.detailsLoadFailed')} onRetry={() => void query.refetch()} />
      ) : !m || !query.data ? (
        <Skeleton height="8rem" />
      ) : (
        <div className={styles.details}>
          {replay.isError && <ActionError error={replay.error} title={t('inbound.replayFailed')} onReload={() => void query.refetch()} />}
          <Facts
            items={[
              [t('inbound.fields.state'), <InboundStateBadge key="s" state={m.state} />],
              [t('inbound.fields.partner'), m.partnerId],
              [t('inbound.fields.eventType'), <bdi key="e" dir="ltr">{m.eventType}</bdi>],
              [t('inbound.fields.eventId'), <bdi key="i" dir="ltr">{m.eventId}</bdi>],
              [t('inbound.fields.capability'), m.capabilityId],
              [t('inbound.fields.attempts'), m.attempts],
              [t('inbound.fields.received'), when(m.receivedAtUtc)],
              [t('inbound.fields.processed'), when(m.processedAtUtc)],
              [t('calls.fields.errorId'), m.lastErrorId && <CopyValue key="err" value={m.lastErrorId} label={t('common.copyErrorId')} />],
              [t('calls.fields.traceId'), m.traceId && <CopyValue key="tr" value={m.traceId} label={t('common.copyTraceId')} />],
              [t('inbound.fields.receiptId'), <CopyValue key="r" value={m.receiptId} label={t('inbound.copyReceiptId')} />],
            ]}
          />
          {m.lastDetail && <p className={styles.detail}>{m.lastDetail}</p>}
          <Payload title={t('inbound.body')} value={query.data.body} visible={query.data.payloadsVisible} />
        </div>
      )}
    </Dialog>
  );
}
