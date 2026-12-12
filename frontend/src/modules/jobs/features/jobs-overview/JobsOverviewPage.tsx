import { useTranslation } from 'react-i18next';
import { EmptyState, LoadError, Skeleton } from '@shared/ui';
import { useJobsOverviewQuery } from '../../shared/api/jobsOverview';
import { ServiceCard } from './components/ServiceCard';
import styles from './JobsOverviewPage.module.scss';

/**
 * `/jobs`: one card per job service the user may see (`GET /api/jobs/overview`, already filtered by permission), with
 * its live counts, refreshed every 5 s while the tab is visible. A worker that did not answer shows "Unavailable".
 */
export function JobsOverviewPage() {
  const { t } = useTranslation('jobs');
  const overviewQuery = useJobsOverviewQuery();
  const services = overviewQuery.data;

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('overview.title')}</h1>
        <p className={styles.subtitle}>{t('overview.subtitle')}</p>
      </header>

      {overviewQuery.isError && !services ? (
        <LoadError error={overviewQuery.error} title={t('overview.loadFailed')} onRetry={() => void overviewQuery.refetch()} />
      ) : !services ? (
        <div className={styles.cards} aria-busy>
          <Skeleton height="10rem" />
          <Skeleton height="10rem" />
        </div>
      ) : services.length === 0 ? (
        <EmptyState title={t('overview.emptyTitle')}>{t('overview.emptyBody')}</EmptyState>
      ) : (
        <ul role="list" className={styles.cards}>
          {services.map((item) => (
            <li key={item.service}>
              <ServiceCard item={item} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
