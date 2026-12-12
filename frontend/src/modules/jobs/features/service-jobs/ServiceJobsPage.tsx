import { useTranslation } from 'react-i18next';
import { Link, useParams, useSearchParams } from 'react-router';
import { Alert } from '@shared/ui';
import { useJobsOverviewQuery } from '../../shared/api/jobsOverview';
import { ServiceStatusBadge } from '../../shared/components/ServiceStatusBadge';
import { useJobLabels } from '../../shared/lib/useJobLabels';
import { DefinitionsTab } from './DefinitionsTab';
import { JobsTabs } from './components/JobsTabs';
import { RunsTab } from './RunsTab';
import styles from './ServiceJobsPage.module.scss';

type TabId = 'definitions' | 'runs';
const TAB_PREFIX = 'jobs-service';

/**
 * `/jobs/:service`: the service's definitions and runs in two tabs (`?tab=runs`). Its names and whether its worker
 * answers come from the overview; a service the user may not see says so instead of showing empty tabs.
 */
export function ServiceJobsPage() {
  const { t } = useTranslation('jobs');
  const labels = useJobLabels();
  const { service = '' } = useParams();
  const [params, setParams] = useSearchParams();
  const tab: TabId = params.get('tab') === 'runs' ? 'runs' : 'definitions';
  const overviewQuery = useJobsOverviewQuery();
  const item = overviewQuery.data?.find((s) => s.service === service);
  const notVisible = overviewQuery.data !== undefined && (!item || item.status === 'forbidden');

  const selectTab = (next: TabId) => setParams(next === 'runs' ? { tab: 'runs' } : {}, { replace: true });

  return (
    <div className={styles.page}>
      <nav aria-label={t('breadcrumb')}>
        <Link to="/jobs" className={styles.back}>
          {t('service.back')}
        </Link>
      </nav>
      <header className={styles.header}>
        <h1>{item ? t('service.title', { name: labels.name(item) }) : t('service.title', { name: service })}</h1>
        {item && <ServiceStatusBadge status={item.status} />}
      </header>

      {notVisible ? (
        <Alert tone="warning" title={t('service.notVisibleTitle')}>
          {t('service.notVisibleBody')}
        </Alert>
      ) : (
        <>
          {item?.status === 'unavailable' && (
            <Alert tone="warning" title={t('service.unavailableTitle')}>
              {t('service.unavailableBody')}
            </Alert>
          )}
          <JobsTabs<TabId>
            tabs={[
              { id: 'definitions', label: t('tabs.definitions') },
              { id: 'runs', label: t('tabs.runs') },
            ]}
            selected={tab}
            idPrefix={TAB_PREFIX}
            label={t('tabs.label')}
            onSelect={selectTab}
          />
          <section id={`${TAB_PREFIX}-panel-${tab}`} role="tabpanel" aria-labelledby={`${TAB_PREFIX}-tab-${tab}`} className={styles.panel}>
            {tab === 'definitions' ? <DefinitionsTab service={service} /> : <RunsTab service={service} />}
          </section>
        </>
      )}
    </div>
  );
}
