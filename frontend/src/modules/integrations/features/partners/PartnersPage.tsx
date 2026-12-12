import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import type { PartnerDto } from '@shared/api/generated/integration/model';
import { Can } from '@shared/auth/permissions';
import { Badge, Button, DataTable, EmptyState, LoadError, type Column } from '@shared/ui';
import { integrationsPermissions } from '../../permissions';
import { useConnectorsQuery } from '../catalog';
import { usePartnersQuery } from './api/usePartnersApi';
import { PartnerFormDialog } from './components/PartnerFormDialog';
import styles from './PartnersPage.module.scss';

/** `/integrations/partners` (docs/plans/INTEGRATION-PLAN.md §13): partners that call us, their state and active key count. */
export function PartnersPage() {
  const { t } = useTranslation('integrations');
  const navigate = useNavigate();
  const partners = usePartnersQuery();
  const connectors = useConnectorsQuery();
  const [creating, setCreating] = useState(false);

  const columns: Column<PartnerDto>[] = [
    {
      key: 'name',
      header: t('partners.fields.name'),
      cell: (p) => <Link to={`/integrations/partners/${encodeURIComponent(p.id)}`}>{p.name}</Link>,
    },
    { key: 'id', header: t('partners.fields.id'), cell: (p) => <bdi dir="ltr" className={styles.code}>{p.id}</bdi> },
    { key: 'connector', header: t('partners.fields.connector'), cell: (p) => p.connectorId },
    {
      key: 'state',
      header: t('partners.fields.state'),
      cell: (p) => <Badge tone={p.enabled ? 'success' : 'neutral'}>{p.enabled ? t('overview.enabled') : t('overview.disabled')}</Badge>,
    },
    { key: 'keys', header: t('partners.fields.activeKeys'), align: 'end', cell: (p) => p.keys.filter((k) => k.active).length },
  ];

  return (
    <div className={styles.page}>
      <header className={styles.header}>
        <div>
          <h1>{t('partners.title')}</h1>
          <p className={styles.subtitle}>{t('partners.subtitle')}</p>
        </div>
        <Can permission={integrationsPermissions.manage}>
          <Button variant="primary" disabled={!connectors.data} onClick={() => setCreating(true)}>
            {t('partners.create')}
          </Button>
        </Can>
      </header>
      {partners.isError ? (
        <LoadError error={partners.error} title={t('partners.loadFailed')} onRetry={() => void partners.refetch()} />
      ) : (
        <DataTable
          columns={columns}
          rows={partners.data}
          getRowId={(p) => p.id}
          isLoading={partners.isPending}
          empty={<EmptyState title={t('partners.empty')} />}
          caption={t('partners.title')}
        />
      )}
      {creating && connectors.data && (
        <PartnerFormDialog
          connectors={connectors.data}
          onClose={() => setCreating(false)}
          onSaved={(p) => void navigate(`/integrations/partners/${encodeURIComponent(p.id)}`)}
          onReload={() => void partners.refetch()}
        />
      )}
    </div>
  );
}
