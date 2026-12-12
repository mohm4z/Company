import { useTranslation } from 'react-i18next';
import type { ConnectionDto, ConnectionTestResultDto } from '@shared/api/generated/integration/model';
import { Badge, Button } from '@shared/ui';
import { OutcomeBadge } from '../../../shared/components/Badges';
import { CopyValue } from '../../../shared/components/CopyValue';
import { allows } from '../../../shared/lib/requests';
import styles from './ConnectionHeader.module.scss';

export interface ConnectionHeaderProps {
  connection: ConnectionDto;
  isToggling: boolean;
  isTesting: boolean;
  testResult?: ConnectionTestResultDto;
  onToggle: (enable: boolean) => void;
  onTest: () => void;
}

/** Name, connector, state and the Enable / Disable and Test buttons (each only when `actions` allows it). */
export function ConnectionHeader({ connection: c, isToggling, isTesting, testResult, onToggle, onTest }: ConnectionHeaderProps) {
  const { t } = useTranslation('integrations');
  return (
    <header className={styles.header}>
      <div>
        <h1>{c.name}</h1>
        <p className={styles.subtitle}>
          <bdi>{c.connectorName ?? c.connectorId}</bdi> · <bdi dir="ltr">{c.id}</bdi>{' '}
          <Badge tone={c.enabled ? 'success' : 'neutral'}>{c.enabled ? t('overview.enabled') : t('overview.disabled')}</Badge>
        </p>
        {testResult && (
          <p className={styles.test} role="status">
            {t('connection.testResult')} <OutcomeBadge outcome={testResult.outcome} /> {t('common.durationMs', { value: testResult.durationMs })}
            {testResult.detail && <span>{testResult.detail}</span>}
            {testResult.errorId && <CopyValue value={testResult.errorId} label={t('common.copyErrorId')} />}
          </p>
        )}
      </div>
      <div className={styles.buttons}>
        {allows(c, 'test') && (
          <Button isLoading={isTesting} onClick={onTest}>
            {t('connection.test')}
          </Button>
        )}
        {allows(c, 'disable') && (
          <Button variant="danger" isLoading={isToggling} onClick={() => onToggle(false)}>
            {t('connection.disable')}
          </Button>
        )}
        {allows(c, 'enable') && (
          <Button variant="primary" isLoading={isToggling} onClick={() => onToggle(true)}>
            {t('connection.enable')}
          </Button>
        )}
      </div>
    </header>
  );
}
