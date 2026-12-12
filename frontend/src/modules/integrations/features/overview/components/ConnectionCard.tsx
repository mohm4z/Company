import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { ConnectionOverviewDto, ConnectionTestResultDto } from '@shared/api/generated/integration/model';
import { formatDateTime, formatNumber } from '@shared/lib/format';
import { Button } from '@shared/ui';
import { ConnectionBadge, HealthBadge, OutcomeBadge } from '../../../shared/components/Badges';
import { CopyValue } from '../../../shared/components/CopyValue';
import { allows } from '../../../shared/lib/requests';
import styles from './ConnectionCard.module.scss';

export interface ConnectionCardProps {
  connection: ConnectionOverviewDto;
  isToggling: boolean;
  isTesting: boolean;
  /** The answer of the last "Test connection" pressed on this card. */
  testResult?: ConnectionTestResultDto;
  onToggle: (enable: boolean) => void;
  onTest: () => void;
}

/** One connection on the overview: health, badges, the enabled switch and "Test" (both only when its `actions` allow). */
export function ConnectionCard({ connection: c, isToggling, isTesting, testResult, onToggle, onTest }: ConnectionCardProps) {
  const { t, i18n } = useTranslation('integrations');
  const canToggle = allows(c, c.enabled ? 'disable' : 'enable');
  const n = (value: number) => formatNumber(value, i18n.language);

  return (
    <article className={styles.card} aria-labelledby={`conn-${c.id}`}>
      <header className={styles.header}>
        <div>
          <h2 id={`conn-${c.id}`} className={styles.name}>
            <Link to={`/integrations/connections/${encodeURIComponent(c.id)}`}>{c.name}</Link>
          </h2>
          <p className={styles.connector}>
            <bdi>{c.connectorName ?? c.connectorId}</bdi>
          </p>
        </div>
        <HealthBadge health={c.health} />
      </header>

      {c.badges.length > 0 && (
        <ul className={styles.badges} aria-label={t('overview.badgesLabel')}>
          {c.badges.map((badge) => (
            <li key={badge}>
              <ConnectionBadge badge={badge} />
            </li>
          ))}
        </ul>
      )}

      <dl className={styles.stats}>
        <div>
          <dt>{t('overview.calls24h')}</dt>
          <dd>{n(c.calls24h)}</dd>
        </div>
        <div>
          <dt>{t('overview.failures24h')}</dt>
          <dd className={c.failures24h > 0 ? styles.bad : undefined}>{n(c.failures24h)}</dd>
        </div>
        <div>
          <dt>{t('overview.asyncWaiting')}</dt>
          <dd>{n(c.asyncWaitingRetry + c.asyncPaused)}</dd>
        </div>
        <div>
          <dt>{t('overview.asyncFailed')}</dt>
          <dd className={c.asyncFailed > 0 ? styles.bad : undefined}>{n(c.asyncFailed)}</dd>
        </div>
        <div>
          <dt>{t('overview.inboundFailed')}</dt>
          <dd className={c.inboundFailed > 0 ? styles.bad : undefined}>{n(c.inboundFailed)}</dd>
        </div>
        <div>
          <dt>{t('overview.lastCall')}</dt>
          <dd>{c.lastCallAtUtc ? formatDateTime(c.lastCallAtUtc, i18n.language) : '—'}</dd>
        </div>
      </dl>

      <footer className={styles.footer}>
        {canToggle ? (
          <label className={styles.switch}>
            <input
              type="checkbox"
              role="switch"
              checked={c.enabled}
              disabled={isToggling}
              onChange={(event) => onToggle(event.target.checked)}
              aria-label={`${t('overview.enabled')} ${c.name}`}
            />
            <span>{c.enabled ? t('overview.enabled') : t('overview.disabled')}</span>
          </label>
        ) : (
          <span className={styles.state}>{c.enabled ? t('overview.enabled') : t('overview.disabled')}</span>
        )}
        {allows(c, 'test') && (
          <Button size="sm" isLoading={isTesting} onClick={onTest} aria-label={`${t('connection.test')} ${c.name}`}>
            {t('connection.test')}
          </Button>
        )}
      </footer>

      {testResult && (
        <p className={styles.test} role="status">
          {t('connection.testResult')} <OutcomeBadge outcome={testResult.outcome} /> {t('common.durationMs', { value: testResult.durationMs })}
          {testResult.errorId && <CopyValue value={testResult.errorId} label={t('common.copyErrorId')} />}
        </p>
      )}
    </article>
  );
}
