import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { BindingDto } from '@shared/api/generated/integration/model';
import { Badge, DataTable, type Column } from '@shared/ui';
import styles from './Tabs.module.scss';

export interface BindingsTabProps {
  connectionId: string;
  /** Every binding of the capabilities this connection's connector serves. */
  bindings: readonly BindingDto[] | undefined;
  isLoading: boolean;
}

/** Which capabilities use this connection; bindings are changed on the Capabilities screen. */
export function BindingsTab({ connectionId, bindings, isLoading }: BindingsTabProps) {
  const { t } = useTranslation('integrations');
  const columns: Column<BindingDto>[] = [
    { key: 'capability', header: t('capabilities.fields.capability'), cell: (b) => <bdi dir="ltr">{b.capabilityId}</bdi> },
    {
      key: 'bound',
      header: t('capabilities.fields.connection'),
      cell: (b) =>
        b.connectionId === connectionId ? (
          <Badge tone={b.enabled ? 'success' : 'neutral'}>{b.enabled ? t('bindings.boundHere') : t('bindings.boundHereDisabled')}</Badge>
        ) : b.connectionId ? (
          <span>{t('bindings.boundTo', { connection: b.connectionId })}</span>
        ) : (
          <Badge tone="warning">{t('badges.notBound')}</Badge>
        ),
    },
    { key: 'operations', header: t('capabilities.fields.operations'), cell: (b) => b.operations.map((o) => o.id).join(', ') },
  ];
  return (
    <div className={styles.panel}>
      <DataTable columns={columns} rows={bindings} getRowId={(b) => b.capabilityId} isLoading={isLoading} caption={t('connection.tabs.bindings')} />
      <Link className={styles.link} to="/integrations/capabilities">
        {t('bindings.change')}
      </Link>
    </div>
  );
}
