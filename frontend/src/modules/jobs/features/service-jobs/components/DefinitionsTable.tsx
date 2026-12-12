import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { JobDefinitionDto } from '@shared/api/generated/jobs/model';
import { formatDateTime } from '@shared/lib/format';
import { Badge, Button, DataTable, type Column } from '@shared/ui';
import { RunStateChip } from '../../../shared/components/RunStateChip';
import { useJobLabels } from '../../../shared/lib/useJobLabels';
import styles from './DefinitionsTable.module.scss';

export type DefinitionAction = 'run' | 'runAt' | 'pause' | 'resume';

export interface DefinitionsTableProps {
  service: string;
  definitions: readonly JobDefinitionDto[] | undefined;
  isLoading: boolean;
  empty: ReactNode;
  onAction: (definition: JobDefinitionDto, action: DefinitionAction) => void;
}

/**
 * Name, kind, schedule (in words, the cron and its time zone), next run, last run, paused, and the buttons the
 * definition's `actions` allow (nothing else decides them). Presentational.
 */
export function DefinitionsTable({ service, definitions, isLoading, empty, onAction }: DefinitionsTableProps) {
  const { t, i18n } = useTranslation('jobs');
  const labels = useJobLabels();
  const when = (value: string | null) => (value ? <time dateTime={value}>{formatDateTime(value, i18n.language)}</time> : '—');

  const columns: Column<JobDefinitionDto>[] = [
    {
      key: 'name',
      header: t('definitions.columns.name'),
      cell: (d) => (
        <div className={styles.name}>
          <span className={styles.title}>{labels.name(d)}</span>
          <span className={styles.description}>{labels.description(d)}</span>
          <bdi dir="ltr" className={styles.id}>
            {d.id}
          </bdi>
        </div>
      ),
    },
    { key: 'kind', header: t('definitions.columns.kind'), cell: (d) => labels.kind(d.kind) },
    {
      key: 'schedule',
      header: t('definitions.columns.schedule'),
      cell: (d) => {
        if (!d.cron) return <span className={styles.muted}>{t('definitions.noSchedule')}</span>;
        const words = labels.schedule(d.cron);
        return (
          <div className={styles.schedule}>
            {words && <span>{words}</span>}
            <span className={styles.cron}>
              <bdi dir="ltr" className={styles.id}>
                {d.cron}
              </bdi>
              {d.timeZone && (
                <span>
                  {' '}
                  (<bdi dir="ltr">{d.timeZone}</bdi>)
                </span>
              )}
            </span>
          </div>
        );
      },
    },
    { key: 'next', header: t('definitions.columns.nextRun'), cell: (d) => (d.paused ? '—' : when(d.nextRunAtUtc)) },
    {
      key: 'last',
      header: t('definitions.columns.lastRun'),
      cell: (d) =>
        d.lastRun ? (
          <div className={styles.lastRun}>
            <RunStateChip state={d.lastRun.state} />
            <Link to={`/jobs/${service}/runs/${d.lastRun.runId}`} className={styles.link} aria-label={t('definitions.openRun', { runId: d.lastRun.runId })}>
              {when(d.lastRun.finishedAtUtc ?? d.lastRun.createdAtUtc)}
            </Link>
          </div>
        ) : (
          <span className={styles.muted}>{t('definitions.never')}</span>
        ),
    },
    {
      key: 'paused',
      header: t('definitions.columns.paused'),
      cell: (d) => (d.paused ? <Badge tone="warning">{t('definitions.paused')}</Badge> : <span className={styles.muted}>{t('definitions.active')}</span>),
    },
    {
      key: 'actions',
      header: (
        <span className={styles.header}>
          <span className={styles.hidden}>{t('definitions.columns.actions')}</span>
        </span>
      ),
      align: 'end',
      cell: (d) => {
        const name = labels.name(d);
        return (
          <div className={styles.actions}>
            {d.actions.run && (
              <Button size="sm" variant="primary" onClick={() => onAction(d, 'run')} aria-label={t('definitions.runNowOf', { name })}>
                {t('definitions.runNow')}
              </Button>
            )}
            {d.actions.runAt && (
              <Button size="sm" onClick={() => onAction(d, 'runAt')} aria-label={t('definitions.runAtOf', { name })}>
                {t('definitions.runAt')}
              </Button>
            )}
            {d.actions.pause && (
              <Button size="sm" variant="ghost" onClick={() => onAction(d, 'pause')} aria-label={t('definitions.pauseOf', { name })}>
                {t('definitions.pause')}
              </Button>
            )}
            {d.actions.resume && (
              <Button size="sm" variant="ghost" onClick={() => onAction(d, 'resume')} aria-label={t('definitions.resumeOf', { name })}>
                {t('definitions.resume')}
              </Button>
            )}
          </div>
        );
      },
    },
  ];

  return <DataTable columns={columns} rows={definitions} getRowId={(d) => d.id} isLoading={isLoading} empty={empty} caption={t('tabs.definitions')} />;
}
