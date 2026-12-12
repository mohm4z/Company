import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { BindingDto, CallerDto } from '@shared/api/generated/integration/model';
import { Badge, Button, DataTable, EmptyState, LoadError, type Column } from '@shared/ui';
import { allows } from '../../shared/lib/requests';
import { useBindingsQuery, useCallersQuery, useConnectionsQuery, useConnectorsQuery } from '../catalog';
import { BindingDialog } from './components/BindingDialog';
import styles from './CapabilitiesPage.module.scss';

/**
 * `/integrations/capabilities` (docs/plans/INTEGRATION-PLAN.md §13): each capability, the connection that serves it and its
 * operations; "Change" when the binding's `actions` allow it. Below: the machine callers and what each may call (read-only).
 */
export function CapabilitiesPage() {
  const { t } = useTranslation('integrations');
  const bindings = useBindingsQuery();
  const connections = useConnectionsQuery();
  const connectors = useConnectorsQuery();
  const callers = useCallersQuery();
  const [editing, setEditing] = useState<BindingDto | null>(null);

  const nameOf = (id: string) => connections.data?.find((c) => c.id === id)?.name ?? id;
  const optionsFor = (capabilityId: string) => {
    const serving = new Set((connectors.data ?? []).filter((c) => c.capabilities.includes(capabilityId)).map((c) => c.id));
    return (connections.data ?? []).filter((c) => serving.has(c.connectorId)).map((c) => ({ value: c.id, label: c.name }));
  };

  const columns: Column<BindingDto>[] = [
    { key: 'capability', header: t('capabilities.fields.capability'), cell: (b) => <bdi dir="ltr" className={styles.code}>{b.capabilityId}</bdi> },
    {
      key: 'connection',
      header: t('capabilities.fields.connection'),
      cell: (b) =>
        b.connectionId ? (
          <span className={styles.cell}>
            <Link to={`/integrations/connections/${encodeURIComponent(b.connectionId)}`}>{nameOf(b.connectionId)}</Link>
            {!b.enabled && <Badge tone="warning">{t('badges.disabled')}</Badge>}
          </span>
        ) : (
          <Badge tone="warning">{t('badges.notBound')}</Badge>
        ),
    },
    {
      key: 'operations',
      header: t('capabilities.fields.operations'),
      cell: (b) => (
        <ul className={styles.ops}>
          {b.operations.map((o) => (
            <li key={o.id}>
              <bdi dir="ltr" className={styles.code}>
                {o.id}
              </bdi>{' '}
              <Badge>{t(`mode.${o.mode}`, o.mode)}</Badge>
            </li>
          ))}
        </ul>
      ),
    },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (b) =>
        allows(b, 'edit') && (
          <Button size="sm" onClick={() => setEditing(b)} aria-label={`${t('capabilities.change')} ${b.capabilityId}`}>
            {t('capabilities.change')}
          </Button>
        ),
    },
  ];

  const callerColumns: Column<CallerDto>[] = [
    { key: 'client', header: t('callers.fields.client'), cell: (c) => <bdi dir="ltr" className={styles.code}>{c.clientId}</bdi> },
    {
      key: 'capabilities',
      header: t('callers.fields.capabilities'),
      cell: (c) => (
        <span className={styles.cell}>
          {c.capabilities.map((cap) => (
            <Badge key={cap}>{cap}</Badge>
          ))}
          {c.unknownCapabilities.map((cap) => (
            <Badge key={cap} tone="danger">
              {t('callers.unknown', { capability: cap })}
            </Badge>
          ))}
        </span>
      ),
    },
    { key: 'topic', header: t('callers.fields.resultsTopic'), cell: (c) => (c.resultsTopic ? <bdi dir="ltr">{c.resultsTopic}</bdi> : '—') },
  ];

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('capabilities.title')}</h1>
        <p className={styles.subtitle}>{t('capabilities.subtitle')}</p>
      </header>
      {bindings.isError ? (
        <LoadError error={bindings.error} title={t('capabilities.loadFailed')} onRetry={() => void bindings.refetch()} />
      ) : (
        <DataTable
          columns={columns}
          rows={bindings.data}
          getRowId={(b) => b.capabilityId}
          isLoading={bindings.isPending}
          empty={<EmptyState title={t('capabilities.empty')} />}
          caption={t('capabilities.title')}
        />
      )}

      <section className={styles.section} aria-labelledby="callers-title">
        <h2 id="callers-title">{t('callers.title')}</h2>
        <p className={styles.subtitle}>{t('callers.subtitle')}</p>
        {callers.isError ? (
          <LoadError error={callers.error} title={t('callers.loadFailed')} onRetry={() => void callers.refetch()} />
        ) : (
          <DataTable
            columns={callerColumns}
            rows={callers.data}
            getRowId={(c) => c.clientId}
            isLoading={callers.isPending}
            empty={<EmptyState title={t('callers.empty')} />}
            caption={t('callers.title')}
          />
        )}
      </section>

      {editing && (
        <BindingDialog
          binding={editing}
          connectionOptions={optionsFor(editing.capabilityId)}
          onClose={() => setEditing(null)}
          onReload={() => void bindings.refetch()}
        />
      )}
    </div>
  );
}
