import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { CustomerDto } from '@shared/api/generated/sales/model';
import { Can } from '@shared/auth/permissions';
import { Badge, Button, DataTable, type BadgeTone, type Column } from '@shared/ui';
import { salesPermissions } from '../../../permissions';
import styles from './CustomersTable.module.scss';

/** Tax number status (backend TaxNumberStatus) → chip tone. */
const statusTones: Readonly<Record<string, BadgeTone>> = { Verified: 'success', Unverified: 'neutral', Revoked: 'warning' };

export interface CustomersTableProps {
  customers: readonly CustomerDto[] | undefined;
  isLoading: boolean;
  empty: ReactNode;
  onEdit: (customer: CustomerDto) => void;
  onDelete: (customer: CustomerDto) => void;
}

/** Presentational: props in, events out. No API calls. */
export function CustomersTable({ customers, isLoading, empty, onEdit, onDelete }: CustomersTableProps) {
  const { t } = useTranslation('sales');

  const columns: Column<CustomerDto>[] = [
    { key: 'name', header: t('customers.fields.name'), cell: (c) => c.name },
    { key: 'email', header: t('customers.fields.email'), cell: (c) => c.email },
    { key: 'phone', header: t('customers.fields.phone'), cell: (c) => <bdi dir="ltr">{c.phone}</bdi> },
    {
      key: 'taxNumber',
      header: t('customers.fields.taxNumber'),
      cell: (c) =>
        c.taxNumber ? (
          <span className={styles.warehouse} title={c.verifiedLegalName ?? undefined}>
            <bdi dir="ltr">{c.taxNumber}</bdi>
            {c.taxNumberStatus && (
              <Badge tone={statusTones[c.taxNumberStatus] ?? 'neutral'}>{t(`customers.taxNumberStatus.${c.taxNumberStatus}`, c.taxNumberStatus)}</Badge>
            )}
          </span>
        ) : (
          <span className={styles.none}>—</span>
        ),
    },
    {
      key: 'crmId',
      header: t('customers.fields.crmId'),
      cell: (c) =>
        c.crmCustomerId ? (
          <bdi dir="ltr" className={styles.code}>
            {c.crmCustomerId}
          </bdi>
        ) : (
          <span className={styles.none} title={t('customers.crmIdPending')}>
            —
          </span>
        ),
    },
    {
      key: 'defaultWarehouse',
      header: t('customers.fields.defaultWarehouse'),
      cell: (c) =>
        c.defaultWarehouseName ? (
          <span className={styles.warehouse}>
            <bdi>{c.defaultWarehouseName}</bdi>
            {c.defaultWarehouseActive === false && <Badge tone="warning">{t('customers.warehouseRemoved')}</Badge>}
          </span>
        ) : (
          <span className={styles.none}>—</span>
        ),
    },
    {
      key: 'actions',
      header: t('customers.actionsColumn'),
      align: 'end',
      width: '15rem',
      cell: (c) => (
        <div className={styles.actions}>
          <Can permission={salesPermissions.customers.manage}>
            <Button size="sm" variant="ghost" onClick={() => onEdit(c)} aria-label={`${t('customers.edit')} ${c.name}`}>
              {t('customers.edit')}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => onDelete(c)} aria-label={`${t('customers.delete')} ${c.name}`}>
              {t('customers.delete')}
            </Button>
          </Can>
          <Can permission={salesPermissions.audit.recordsView}>
            {/* Same strings as the Audit service records: service `Sales`, entity type `Customer`. */}
            <Link className={styles.link} to={`/audit/history/Sales/Customer/${c.id}`} aria-label={`${t('customers.history')} ${c.name}`}>
              {t('customers.history')}
            </Link>
          </Can>
        </div>
      ),
    },
  ];

  return <DataTable columns={columns} rows={customers} getRowId={(c) => c.id} isLoading={isLoading} empty={empty} caption={t('customers.title')} />;
}
