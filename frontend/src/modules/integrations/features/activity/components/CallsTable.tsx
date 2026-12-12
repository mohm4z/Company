import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import type { CallDto } from '@shared/api/generated/integration/model';
import { formatDateTime } from '@shared/lib/format';
import { Button, DataTable, type Column } from '@shared/ui';
import { OutcomeBadge } from '../../../shared/components/Badges';
import styles from './CallsTable.module.scss';

export interface CallsTableProps {
  calls: readonly CallDto[] | undefined;
  isLoading: boolean;
  empty: ReactNode;
  onOpen: (call: CallDto) => void;
  /** Hide the connection column (on a connection's own Activity tab). */
  hideConnection?: boolean;
}

/** Presentational: one row per call (outbound, async attempt, inbound event or query, test). */
export function CallsTable({ calls, isLoading, empty, onOpen, hideConnection }: CallsTableProps) {
  const { t, i18n } = useTranslation('integrations');
  const columns: Column<CallDto>[] = [
    { key: 'at', header: t('calls.fields.at'), cell: (c) => formatDateTime(c.atUtc, i18n.language) },
    { key: 'direction', header: t('calls.fields.direction'), cell: (c) => t(`direction.${c.direction}`, c.direction) },
    {
      key: 'operation',
      header: t('calls.fields.operation'),
      cell: (c) => (
        <bdi dir="ltr" className={styles.code}>
          {c.operation}
        </bdi>
      ),
    },
    ...(hideConnection ? [] : [{ key: 'connection', header: t('calls.fields.connection'), cell: (c: CallDto) => c.connectionId ?? '—' }]),
    { key: 'caller', header: t('calls.fields.caller'), cell: (c) => c.caller ?? '—' },
    { key: 'outcome', header: t('calls.fields.outcome'), cell: (c) => <OutcomeBadge outcome={c.outcome} /> },
    { key: 'duration', header: t('calls.fields.duration'), align: 'end', cell: (c) => t('common.durationMs', { value: c.durationMs }) },
    {
      key: 'open',
      header: t('common.detailsColumn'),
      align: 'end',
      cell: (c) => (
        <Button size="sm" variant="ghost" onClick={() => onOpen(c)} aria-label={`${t('common.details')} ${c.operation} ${formatDateTime(c.atUtc, i18n.language)}`}>
          {t('common.details')}
        </Button>
      ),
    },
  ];
  return <DataTable columns={columns} rows={calls} getRowId={(c) => c.callId} isLoading={isLoading} empty={empty} caption={t('calls.title')} />;
}
