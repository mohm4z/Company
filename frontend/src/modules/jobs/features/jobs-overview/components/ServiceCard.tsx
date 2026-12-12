import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { formatDateTime, formatNumber } from '@shared/lib/format';
import { cx } from '@shared/lib/cx';
import type { JobsOverviewItem } from '../../../shared/api/jobsOverview';
import { ServiceStatusBadge } from '../../../shared/components/ServiceStatusBadge';
import { useJobLabels } from '../../../shared/lib/useJobLabels';
import styles from './ServiceCard.module.scss';

export interface ServiceCardProps {
  item: JobsOverviewItem;
}

/** One job service: running, queued, failed now, the last 24 hours and its servers. Presentational. */
export function ServiceCard({ item }: ServiceCardProps) {
  const { t, i18n } = useTranslation('jobs');
  const labels = useJobLabels();
  const name = labels.name(item);
  const summary = item.summary;
  const number = (value: number) => formatNumber(value, i18n.language);

  return (
    <article className={styles.card} aria-labelledby={`jobs-service-${item.service}`}>
      <header className={styles.header}>
        <h2 id={`jobs-service-${item.service}`} className={styles.name}>
          {item.status === 'forbidden' ? (
            name
          ) : (
            <Link to={`/jobs/${item.service}`} className={styles.link}>
              {name}
            </Link>
          )}
        </h2>
        <ServiceStatusBadge status={item.status} />
      </header>

      {item.status === 'forbidden' ? (
        <p className={styles.note}>{t('overview.noAccessBody')}</p>
      ) : item.status === 'unavailable' || !summary ? (
        <p className={styles.note}>{t('overview.unavailableBody')}</p>
      ) : (
        <>
          <dl className={styles.stats}>
            <div className={styles.stat}>
              <dt>{t('overview.running')}</dt>
              <dd>{number(summary.running)}</dd>
            </div>
            <div className={styles.stat}>
              <dt>{t('overview.queued')}</dt>
              <dd>{number(summary.queued)}</dd>
            </div>
            <div className={cx(styles.stat, summary.failed > 0 && styles.danger)}>
              <dt>{t('overview.failedNow')}</dt>
              <dd>{number(summary.failed)}</dd>
            </div>
            <div className={styles.stat}>
              <dt>{t('overview.scheduled')}</dt>
              <dd>{number(summary.scheduled)}</dd>
            </div>
          </dl>
          <dl className={styles.secondary}>
            <div>
              <dt>{t('overview.succeeded24h')}</dt>
              <dd>{number(summary.succeededLast24Hours)}</dd>
            </div>
            <div className={cx(summary.failedLast24Hours > 0 && styles.dangerText)}>
              <dt>{t('overview.failed24h')}</dt>
              <dd>{number(summary.failedLast24Hours)}</dd>
            </div>
            <div className={cx(summary.servers === 0 && styles.warningText)}>
              <dt>{t('overview.servers')}</dt>
              <dd>{number(summary.servers)}</dd>
            </div>
          </dl>
          <p className={styles.observed}>
            {t('overview.observedAt', { time: formatDateTime(summary.observedAtUtc, i18n.language) })}
          </p>
        </>
      )}
    </article>
  );
}
