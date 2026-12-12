import { useTranslation } from 'react-i18next';
import type { JobRunEventDto } from '@shared/api/generated/jobs/model';
import { formatDateTime } from '@shared/lib/format';
import { RunStateChip } from '../../../shared/components/RunStateChip';
import styles from './RunTimeline.module.scss';

export interface RunTimelineProps {
  events: readonly JobRunEventDto[];
}

/** Every state change of the run, oldest first, with its attempt, reason and error id. Presentational. */
export function RunTimeline({ events }: RunTimelineProps) {
  const { t, i18n } = useTranslation('jobs');
  if (events.length === 0) return <p className={styles.muted}>{t('details.noEvents')}</p>;

  return (
    <ol className={styles.timeline}>
      {events.map((event, index) => (
        <li key={`${event.atUtc}-${index}`} className={styles.step}>
          <div className={styles.header}>
            <RunStateChip state={event.state} />
            <time dateTime={event.atUtc} className={styles.time}>
              {formatDateTime(event.atUtc, i18n.language)}
            </time>
            {event.attempt > 0 && <span className={styles.muted}>{t('details.attemptN', { attempt: event.attempt })}</span>}
          </div>
          {event.reason && (
            <p className={styles.reason}>
              <bdi dir="auto">{event.reason}</bdi>
            </p>
          )}
          {event.errorId && (
            <p className={styles.muted}>
              {t('details.errorId')}:{' '}
              <bdi dir="ltr" className={styles.code}>
                {event.errorId}
              </bdi>
            </p>
          )}
        </li>
      ))}
    </ol>
  );
}
