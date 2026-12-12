import { useTranslation } from 'react-i18next';
import type { JobRunAttemptDto } from '@shared/api/generated/jobs/model';
import { formatDateTime } from '@shared/lib/format';
import { DataTable, type Column } from '@shared/ui';
import { RunStateChip } from '../../../shared/components/RunStateChip';
import styles from './AttemptsTable.module.scss';

/** One row per attempt: when it started and ended, how it ended, its error id and safe message. Presentational. */
export function AttemptsTable({ attempts }: { attempts: readonly JobRunAttemptDto[] }) {
  const { t, i18n } = useTranslation('jobs');
  const when = (value: string | null) => (value ? <time dateTime={value}>{formatDateTime(value, i18n.language)}</time> : '—');

  const columns: Column<JobRunAttemptDto>[] = [
    { key: 'attempt', header: t('details.attempts.attempt'), cell: (a) => a.attempt },
    { key: 'started', header: t('details.attempts.started'), cell: (a) => when(a.startedAtUtc) },
    { key: 'ended', header: t('details.attempts.ended'), cell: (a) => when(a.endedAtUtc) },
    { key: 'outcome', header: t('details.attempts.outcome'), cell: (a) => (a.outcome ? <RunStateChip state={a.outcome} /> : '—') },
    {
      key: 'error',
      header: t('details.attempts.error'),
      cell: (a) =>
        a.errorId || a.message ? (
          <span className={styles.error}>
            {a.message && <bdi dir="auto">{a.message}</bdi>}
            {a.errorId && (
              <bdi dir="ltr" className={styles.code}>
                {a.errorId}
              </bdi>
            )}
          </span>
        ) : (
          '—'
        ),
    },
  ];

  return (
    <DataTable
      columns={columns}
      rows={attempts}
      getRowId={(a) => String(a.attempt)}
      caption={t('details.attempts.title')}
      empty={<p className={styles.muted}>{t('details.attempts.none')}</p>}
    />
  );
}
