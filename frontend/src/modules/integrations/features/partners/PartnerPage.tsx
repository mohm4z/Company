import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import type { PartnerKeyDto } from '@shared/api/generated/integration/model';
import { formatDateTime } from '@shared/lib/format';
import { Badge, Button, ConfirmDialog, DataTable, EmptyState, LoadError, Skeleton, type Column } from '@shared/ui';
import { ActionError } from '../../shared/components/ActionError';
import { CopyValue } from '../../shared/components/CopyValue';
import { Facts } from '../../shared/components/Facts';
import { allows } from '../../shared/lib/requests';
import { useConnectorsQuery } from '../catalog';
import { usePartnerQuery, useRevokePartnerKeyMutation, useSetPartnerEnabledMutation } from './api/usePartnersApi';
import { CreateKeyDialog } from './components/CreateKeyDialog';
import { PartnerFormDialog } from './components/PartnerFormDialog';
import styles from './PartnersPage.module.scss';

/** `/integrations/partners/:id`: the partner's settings, Enable / Disable, Edit, and its keys (create, revoke). */
export function PartnerPage() {
  const { t, i18n } = useTranslation('integrations');
  const { partnerId = '' } = useParams();
  const query = usePartnerQuery(partnerId);
  const connectors = useConnectorsQuery();
  const toggle = useSetPartnerEnabledMutation();
  const revoke = useRevokePartnerKeyMutation();
  const [editing, setEditing] = useState(false);
  const [creatingKey, setCreatingKey] = useState(false);
  const [revoking, setRevoking] = useState<PartnerKeyDto | null>(null);
  const when = (value: string | null | undefined) => (value ? formatDateTime(value, i18n.language) : null);

  if (query.isError) {
    return (
      <div className={styles.page}>
        <Link to="/integrations/partners">{t('partners.back')}</Link>
        <LoadError error={query.error} title={t('partners.detailsLoadFailed')} onRetry={() => void query.refetch()} />
      </div>
    );
  }
  if (query.isPending) return <Skeleton height="12rem" />;

  const p = query.data;
  const reload = () => void query.refetch();

  const keyColumns: Column<PartnerKeyDto>[] = [
    { key: 'id', header: t('keys.fields.keyId'), cell: (k) => <CopyValue value={k.keyId} label={t('keys.copyKeyId')} /> },
    { key: 'created', header: t('keys.fields.created'), cell: (k) => when(k.createdAtUtc) },
    { key: 'expires', header: t('keys.fields.expires'), cell: (k) => when(k.expiresAtUtc) ?? t('keys.never') },
    {
      key: 'state',
      header: t('partners.fields.state'),
      cell: (k) =>
        k.revokedAtUtc ? (
          <Badge tone="neutral">{t('keys.revokedOn', { at: when(k.revokedAtUtc) })}</Badge>
        ) : k.active ? (
          <Badge tone="success">{t('keys.active')}</Badge>
        ) : (
          <Badge tone="warning">{t('keys.expired')}</Badge>
        ),
    },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (k) =>
        allows(k, 'revoke') && (
          <Button size="sm" variant="danger" onClick={() => setRevoking(k)} aria-label={`${t('keys.revoke')} ${k.keyId}`}>
            {t('keys.revoke')}
          </Button>
        ),
    },
  ];

  return (
    <div className={styles.page}>
      <Link className={styles.back} to="/integrations/partners">
        {t('partners.back')}
      </Link>
      <header className={styles.header}>
        <div>
          <h1>{p.name}</h1>
          <p className={styles.subtitle}>
            <bdi dir="ltr">{p.id}</bdi> <Badge tone={p.enabled ? 'success' : 'neutral'}>{p.enabled ? t('overview.enabled') : t('overview.disabled')}</Badge>
          </p>
        </div>
        <div className={styles.buttons}>
          {allows(p, 'edit') && connectors.data && <Button onClick={() => setEditing(true)}>{t('partners.edit')}</Button>}
          {allows(p, 'disable') && (
            <Button variant="danger" isLoading={toggle.isPending} onClick={() => toggle.mutate({ id: p.id, enable: false, version: p.version })}>
              {t('connection.disable')}
            </Button>
          )}
          {allows(p, 'enable') && (
            <Button variant="primary" isLoading={toggle.isPending} onClick={() => toggle.mutate({ id: p.id, enable: true, version: p.version })}>
              {t('connection.enable')}
            </Button>
          )}
        </div>
      </header>
      {toggle.isError && <ActionError error={toggle.error} title={t('partners.toggleFailed')} onReload={reload} />}

      <section className={styles.card}>
        <Facts
          items={[
            [t('partners.fields.connector'), p.connectorId],
            [t('partners.fields.allowedEvents'), p.allowedEvents.join(', ')],
            [t('partners.fields.allowedQueries'), p.allowedQueries.join(', ')],
            [t('partners.fields.ipAllowList'), p.ipAllowList.length ? p.ipAllowList.join(', ') : t('partners.anyAddress')],
            [t('partners.fields.rateLimit'), p.rateLimitPerMinute],
            [t('partners.fields.changed'), p.changedAtUtc && `${when(p.changedAtUtc)} · ${p.changedBy ?? ''}`],
          ]}
        />
      </section>

      <section className={styles.section} aria-labelledby="keys-title">
        <div className={styles.header}>
          <h2 id="keys-title">{t('keys.title')}</h2>
          {allows(p, 'createKey') && (
            <Button variant="primary" onClick={() => setCreatingKey(true)}>
              {t('keys.create')}
            </Button>
          )}
        </div>
        {revoke.isError && !revoking && <ActionError error={revoke.error} title={t('keys.revokeFailed')} onReload={reload} />}
        <DataTable columns={keyColumns} rows={p.keys} getRowId={(k) => k.keyId} empty={<EmptyState title={t('keys.empty')} />} caption={t('keys.title')} />
      </section>

      {editing && connectors.data && (
        <PartnerFormDialog partner={p} connectors={connectors.data} onClose={() => setEditing(false)} onSaved={() => setEditing(false)} onReload={reload} />
      )}
      {creatingKey && <CreateKeyDialog partnerId={p.id} onClose={() => setCreatingKey(false)} />}
      <ConfirmDialog
        open={!!revoking}
        title={t('keys.revokeTitle')}
        confirmLabel={t('keys.revoke')}
        tone="danger"
        isPending={revoke.isPending}
        error={revoke.isError ? <ActionError error={revoke.error} title={t('keys.revokeFailed')} onReload={reload} /> : undefined}
        onConfirm={() => revoking && revoke.mutate({ id: p.id, keyId: revoking.keyId }, { onSuccess: () => setRevoking(null) })}
        onCancel={() => setRevoking(null)}
      >
        {t('keys.revokeBody', { keyId: revoking?.keyId })}
      </ConfirmDialog>
    </div>
  );
}
