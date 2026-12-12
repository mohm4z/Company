import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { JobRunDto } from '@shared/api/generated/jobs/model';
import { formatDateTime } from '@shared/lib/format';
import { DataTable, type Column } from '@shared/ui';
import { ProgressBar } from '../../../shared/components/ProgressBar';
import { RunStateChip } from '../../../shared/components/RunStateChip';
import { displayState } from '../../../shared/lib/runState';
import { useJobLabels } from '../../../shared/lib/useJobLabels';
import styles from './RunsTable.module.scss';

export interface RunsTableProps {
  service: string;
  runs: readonly JobRunDto[] | undefined;
  isLoading: boolean;
  empty: ReactNode;
  /** For tests; defaults to the current time. */
  now?: number;
}

/** Runs, newest first: id (link to the details), job, trigger, state, progress, times, attempt. Presentational. */
export function RunsTable({ service, runs, isLoading, empty, now }: RunsTableProps) {
  const { t, i18n } = useTranslation('jobs');
  const labels = useJobLabels();
  const when = (value: string | null) => (value ? <time dateTime={value}>{formatDateTime(value, i18n.language)}</time> : '—');

  const columns: Column<JobRunDto>[] = [
    {
      key: 'run',
      header: t('runs.columns.run'),
      cell: (r) => (
        <Link to={`/jobs/${service}/runs/${r.runId}`} className={styles.link} aria-label={t('runs.openRun', { runId: r.runId })}>
          <bdi dir="ltr">#{r.runId}</bdi>
        </Link>
      ),
    },
    { key: 'definition', header: t('runs.columns.definition'), cell: (r) => labels.name({ name: r.definitionName, nameAr: r.definitionNameAr }) },
    { key: 'trigger', header: t('runs.columns.trigger'), cell: (r) => labels.trigger(r.trigger) },
    {
      key: 'state',
      header: t('runs.columns.state'),
      cell: (r) => (
        <div className={styles.state}>
          <RunStateChip state={r.state} scheduledForUtc={r.scheduledForUtc} now={now} />
          {r.scheduledForUtc && (r.state === 'Scheduled' || displayState(r, now) === 'Due') && (
            <span className={styles.muted}>
              {displayState(r, now) === 'Due'
                ? t('runs.dueSince', { time: formatDateTime(r.scheduledForUtc, i18n.language) })
                : t('runs.scheduledFor', { time: formatDateTime(r.scheduledForUtc, i18n.language) })}
            </span>
          )}
          {r.state === 'Failed' && r.errorMessage && <span className={styles.error}>{r.errorMessage}</span>}
        </div>
      ),
    },
    { key: 'progress', header: t('runs.columns.progress'), cell: (r) => <ProgressBar progress={r.progress} compact /> },
    { key: 'created', header: t('runs.columns.created'), cell: (r) => when(r.createdAtUtc) },
    { key: 'finished', header: t('runs.columns.finished'), cell: (r) => when(r.finishedAtUtc) },
    { key: 'attempt', header: t('runs.columns.attempt'), align: 'end', cell: (r) => r.attempt },
  ];

  return <DataTable columns={columns} rows={runs} getRowId={(r) => r.runId} isLoading={isLoading} empty={empty} caption={t('tabs.runs')} />;
}
