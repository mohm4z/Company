import { useTranslation } from 'react-i18next';
import { Badge } from '@shared/ui';
import type { JobsServiceStatus } from '../api/jobsOverview';

/** "Unavailable" when the worker did not answer, "No access" when it refused the user; nothing when it is fine. */
export function ServiceStatusBadge({ status }: { status: JobsServiceStatus }) {
  const { t } = useTranslation('jobs');
  if (status === 'unavailable') return <Badge tone="warning">{t('overview.unavailable')}</Badge>;
  if (status === 'forbidden') return <Badge tone="neutral">{t('overview.noAccess')}</Badge>;
  return null;
}
