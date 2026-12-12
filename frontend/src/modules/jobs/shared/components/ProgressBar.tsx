import { useTranslation } from 'react-i18next';
import type { RunProgress } from '../lib/types';
import { formatNumber } from '@shared/lib/format';
import { progressPercent } from '../lib/runState';
import styles from './ProgressBar.module.scss';

export interface ProgressBarProps {
  progress: RunProgress | null;
  /** Compact form for table cells: no step name. */
  compact?: boolean;
}

/**
 * A run's progress: a bar with "done / total" when the total is known, otherwise a counter (§7). Nothing when the run
 * has reported no progress. Presentational.
 */
export function ProgressBar({ progress, compact = false }: ProgressBarProps) {
  const { t, i18n } = useTranslation('jobs');
  if (!progress) return <span className={styles.none}>—</span>;
  const percent = progressPercent(progress);
  const done = formatNumber(progress.done, i18n.language);
  const text =
    percent === null
      ? t('progress.counter', { done })
      : t('progress.ofTotal', { done, total: formatNumber(progress.total ?? 0, i18n.language), percent });

  return (
    <div className={styles.progress}>
      {percent !== null && (
        <div
          className={styles.track}
          role="progressbar"
          aria-valuemin={0}
          aria-valuemax={100}
          aria-valuenow={percent}
          aria-label={t('progress.label')}
        >
          <div className={styles.bar} style={{ inlineSize: `${percent}%` }} />
        </div>
      )}
      <span className={styles.text}>
        {!compact && progress.step && (
          <bdi dir="ltr" className={styles.step}>
            {progress.step}
          </bdi>
        )}
        {text}
      </span>
    </div>
  );
}
