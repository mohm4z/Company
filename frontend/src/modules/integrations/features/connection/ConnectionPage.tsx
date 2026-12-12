import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams, useSearchParams } from 'react-router';
import type { ConnectionTestResultDto } from '@shared/api/generated/integration/model';
import { Alert, ConfirmDialog, ErrorAlert, LoadError, Skeleton } from '@shared/ui';
import { ActionError } from '../../shared/components/ActionError';
import { ConnectionActivity } from '../activity';
import { useBindingsQuery, useConnectionQuery, useConnectorsQuery, useSetConnectionEnabledMutation, useTestConnectionMutation } from '../catalog';
import { BindingsTab } from './components/BindingsTab';
import { ConnectionHeader } from './components/ConnectionHeader';
import { PoliciesTab } from './components/PoliciesTab';
import { SecretsTab } from './components/SecretsTab';
import { SettingsTab } from './components/SettingsTab';
import styles from './ConnectionPage.module.scss';

const TABS = ['settings', 'secrets', 'policies', 'bindings', 'activity'] as const;
type Tab = (typeof TABS)[number];

/** `/integrations/connections/:id` (docs/plans/INTEGRATION-PLAN.md §13): Settings, Secrets, Policies, Bindings, Activity. */
export function ConnectionPage() {
  const { t } = useTranslation('integrations');
  const { connectionId = '' } = useParams();
  const [searchParams, setSearchParams] = useSearchParams();
  const tab: Tab = (TABS as readonly string[]).includes(searchParams.get('tab') ?? '') ? (searchParams.get('tab') as Tab) : 'settings';
  const query = useConnectionQuery(connectionId);
  const connectors = useConnectorsQuery();
  const bindings = useBindingsQuery();
  const toggle = useSetConnectionEnabledMutation();
  const test = useTestConnectionMutation();
  const [testResult, setTestResult] = useState<ConnectionTestResultDto>();
  const [confirmDisable, setConfirmDisable] = useState(false);
  const [saved, setSaved] = useState(false);

  if (query.isError) {
    return (
      <div className={styles.page}>
        <Link to="/integrations">{t('connection.back')}</Link>
        <LoadError error={query.error} title={t('connection.loadFailed')} onRetry={() => void query.refetch()} />
      </div>
    );
  }
  if (query.isPending) return <Skeleton height="12rem" />;

  const connection = query.data;
  const connector = connectors.data?.find((c) => c.id === connection.connectorId);
  const capabilities = new Set(connector?.capabilities ?? connection.boundCapabilities);
  const reload = () => void query.refetch();
  const setEnabled = (enable: boolean) =>
    toggle.mutate({ id: connection.id, enable, version: connection.version }, { onSuccess: () => setConfirmDisable(false) });

  return (
    <div className={styles.page}>
      <Link className={styles.back} to="/integrations">
        {t('connection.back')}
      </Link>
      <ConnectionHeader
        connection={connection}
        isToggling={toggle.isPending}
        isTesting={test.isPending}
        testResult={testResult}
        onToggle={(enable) => (enable ? setEnabled(true) : setConfirmDisable(true))}
        onTest={() => test.mutate(connection.id, { onSuccess: setTestResult })}
      />
      {toggle.isError && !confirmDisable && <ActionError error={toggle.error} title={t('overview.toggleFailed')} onReload={reload} />}
      {test.isError && <ErrorAlert error={test.error} title={t('connection.testFailed')} />}

      <div role="tablist" aria-label={t('connection.tabsLabel')} className={styles.tabs}>
        {TABS.map((name) => (
          <button
            key={name}
            type="button"
            role="tab"
            id={`tab-${name}`}
            aria-selected={tab === name}
            aria-controls={`panel-${name}`}
            className={tab === name ? `${styles.tab} ${styles.active}` : styles.tab}
            onClick={() => {
              setSaved(false);
              setSearchParams({ tab: name }, { replace: true });
            }}
          >
            {t(`connection.tabs.${name}`)}
          </button>
        ))}
      </div>

      <section role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`} className={styles.panel}>
        {tab === 'settings' &&
          (connectors.isPending ? (
            <Skeleton height="8rem" />
          ) : (
            <>
              {saved && <Alert tone="success" title={t('connection.saved')} />}
              <SettingsTab
                key={connection.version}
                connection={connection}
                schema={connector?.settingsSchema}
                onReload={reload}
                onSaved={() => setSaved(true)}
              />
            </>
          ))}
        {tab === 'secrets' && <SecretsTab connection={connection} secretNames={connector?.secretNames ?? []} onReload={reload} />}
        {tab === 'policies' && <PoliciesTab connection={connection} onReload={reload} />}
        {tab === 'bindings' && (
          <BindingsTab
            connectionId={connection.id}
            bindings={bindings.data?.filter((b) => capabilities.has(b.capabilityId) || b.connectionId === connection.id)}
            isLoading={bindings.isPending}
          />
        )}
        {tab === 'activity' && <ConnectionActivity connectionId={connection.id} />}
      </section>

      <ConfirmDialog
        open={confirmDisable}
        title={t('connection.disableTitle', { name: connection.name })}
        confirmLabel={t('connection.disable')}
        tone="danger"
        isPending={toggle.isPending}
        error={toggle.isError ? <ActionError error={toggle.error} title={t('overview.toggleFailed')} onReload={reload} /> : undefined}
        onConfirm={() => setEnabled(false)}
        onCancel={() => setConfirmDisable(false)}
      >
        {t('connection.disableBody')}
      </ConfirmDialog>
    </div>
  );
}
