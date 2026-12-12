import { useTranslation } from 'react-i18next';
import { formatDateTime } from '@shared/lib/format';
import { Dialog, LoadError, Skeleton } from '@shared/ui';
import { OutcomeBadge } from '../../../shared/components/Badges';
import { CopyValue } from '../../../shared/components/CopyValue';
import { Facts } from '../../../shared/components/Facts';
import { Payload } from '../../../shared/components/Payload';
import { useCallQuery } from '../api/useCallsApi';
import styles from './CallDetailsDialog.module.scss';

export interface CallDetailsDialogProps {
  callId: string | null;
  onClose: () => void;
}

/** One call: outcome, duration, error id (copy), trace id (copy), and the masked bodies when the user may see them. */
export function CallDetailsDialog({ callId, onClose }: CallDetailsDialogProps) {
  const { t, i18n } = useTranslation('integrations');
  const query = useCallQuery(callId);
  const call = query.data?.call;

  return (
    <Dialog open={!!callId} onClose={onClose} title={t('calls.detailsTitle')} size="wide">
      {query.isError ? (
        <LoadError error={query.error} title={t('calls.detailsLoadFailed')} onRetry={() => void query.refetch()} />
      ) : !call || !query.data ? (
        <Skeleton height="8rem" />
      ) : (
        <div className={styles.details}>
          <Facts
            items={[
              [t('calls.fields.outcome'), <OutcomeBadge key="o" outcome={call.outcome} />],
              [t('calls.fields.at'), formatDateTime(call.atUtc, i18n.language)],
              [t('calls.fields.direction'), t(`direction.${call.direction}`, call.direction)],
              [t('calls.fields.operation'), <bdi key="op" dir="ltr">{call.operation}</bdi>],
              [t('calls.fields.connection'), call.connectionId],
              [t('calls.fields.caller'), call.caller],
              [t('calls.fields.duration'), t('common.durationMs', { value: call.durationMs })],
              [t('calls.fields.attempt'), call.attempt],
              [t('calls.fields.vendorStatus'), call.vendorStatus],
              [t('calls.fields.errorId'), call.errorId && <CopyValue key="e" value={call.errorId} label={t('common.copyErrorId')} />],
              [t('calls.fields.traceId'), call.traceId && <CopyValue key="tr" value={call.traceId} label={t('common.copyTraceId')} />],
              [t('calls.fields.correlationId'), call.correlationId && <bdi key="c" dir="ltr">{call.correlationId}</bdi>],
              [t('calls.fields.requestId'), call.requestId && <bdi key="r" dir="ltr">{call.requestId}</bdi>],
            ]}
          />
          {call.detail && <p className={styles.detail}>{call.detail}</p>}
          <Payload title={t('calls.request')} value={query.data.requestPayload} visible={query.data.payloadsVisible} />
          <Payload title={t('calls.response')} value={query.data.responsePayload} visible={query.data.payloadsVisible} />
        </div>
      )}
    </Dialog>
  );
}
