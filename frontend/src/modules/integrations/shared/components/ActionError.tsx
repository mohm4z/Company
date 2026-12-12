import { useTranslation } from 'react-i18next';
import { Alert, Button, ErrorAlert } from '@shared/ui';
import { isStale } from '../lib/requests';

export interface ActionErrorProps {
  error: unknown;
  /** Title when the action failed for another reason. */
  title: string;
  /** Loads the record again (after a 412: someone else changed it). */
  onReload: () => void;
}

/** A failed change. A 412 says the record was changed by someone else and offers to reload it; anything else is an ErrorAlert. */
export function ActionError({ error, title, onReload }: ActionErrorProps) {
  const { t } = useTranslation('integrations');
  if (isStale(error)) {
    return (
      <Alert tone="warning" title={t('common.staleTitle')} action={<Button onClick={onReload}>{t('common:actions.reload')}</Button>}>
        {t('common.staleBody')}
      </Alert>
    );
  }
  return <ErrorAlert error={error} title={title} />;
}
