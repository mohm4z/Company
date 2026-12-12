import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { InboundMessageDto, InboundMessageState } from '@shared/api/generated/integration/model';
import { useDebounce } from '@shared/hooks/useDebounce';
import { formatDateTime } from '@shared/lib/format';
import { Button, DataTable, EmptyState, Field, Input, LoadError, Select, type Column } from '@shared/ui';
import { ActionError } from '../../shared/components/ActionError';
import { InboundStateBadge } from '../../shared/components/Badges';
import { allows } from '../../shared/lib/requests';
import { useUrlFilters } from '../../shared/lib/useUrlFilters';
import { useInboundMessagesQuery, useReplayInboundMutation } from './api/useInboundApi';
import { InboundDetailsDialog } from './components/InboundDetailsDialog';
import styles from './InboundPage.module.scss';

const STATES: InboundMessageState[] = ['Received', 'Processed', 'Failed'];
const FILTER_KEYS = ['partner', 'eventType', 'state', 'eventId'] as const;

/** `/integrations/inbound` (docs/plans/INTEGRATION-PLAN.md §13): webhooks received from partners, with Replay from `actions`. */
export function InboundPage() {
  const { t, i18n } = useTranslation('integrations');
  const { values, update, clear, isFiltered } = useUrlFilters(FILTER_KEYS);
  const partner = useDebounce(values.partner, 300);
  const eventType = useDebounce(values.eventType, 300);
  const eventId = useDebounce(values.eventId, 300);
  const [opened, setOpened] = useState<string | null>(null);
  const replay = useReplayInboundMutation();
  const query = useInboundMessagesQuery({
    partner: partner || undefined,
    eventType: eventType || undefined,
    eventId: eventId || undefined,
    state: (values.state || undefined) as InboundMessageState | undefined,
  });
  const rows = useMemo(() => query.data?.pages.flatMap((page) => page.items), [query.data]);

  const columns: Column<InboundMessageDto>[] = [
    { key: 'received', header: t('inbound.fields.received'), cell: (m) => formatDateTime(m.receivedAtUtc, i18n.language) },
    { key: 'partner', header: t('inbound.fields.partner'), cell: (m) => m.partnerId },
    { key: 'event', header: t('inbound.fields.eventType'), cell: (m) => <bdi dir="ltr" className={styles.code}>{m.eventType}</bdi> },
    { key: 'state', header: t('inbound.fields.state'), cell: (m) => <InboundStateBadge state={m.state} /> },
    { key: 'attempts', header: t('inbound.fields.attempts'), align: 'end', cell: (m) => m.attempts },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (m) => (
        <span className={styles.rowActions}>
          <Button size="sm" variant="ghost" onClick={() => setOpened(m.receiptId)} aria-label={`${t('common.details')} ${m.eventType} ${m.eventId}`}>
            {t('common.details')}
          </Button>
          {allows(m, 'replay') && (
            <Button size="sm" isLoading={replay.isPending && replay.variables === m.receiptId} onClick={() => replay.mutate(m.receiptId)} aria-label={`${t('inbound.replay')} ${m.eventId}`}>
              {t('inbound.replay')}
            </Button>
          )}
        </span>
      ),
    },
  ];

  return (
    <div className={styles.page}>
      <header>
        <h1>{t('inbound.title')}</h1>
        <p className={styles.subtitle}>{t('inbound.subtitle')}</p>
      </header>
      <form className={styles.filters} role="search" aria-label={t('inbound.filtersLabel')} onSubmit={(e) => e.preventDefault()}>
        <Field label={t('inbound.fields.partner')}>
          {(props) => <Input {...props} dir="ltr" value={values.partner} onChange={(e) => update({ partner: e.target.value.trim() })} />}
        </Field>
        <Field label={t('inbound.fields.eventType')}>
          {(props) => <Input {...props} dir="ltr" value={values.eventType} onChange={(e) => update({ eventType: e.target.value.trim() })} />}
        </Field>
        <Field label={t('inbound.fields.state')}>
          {(props) => (
            <Select
              {...props}
              options={STATES.map((s) => ({ value: s, label: t(`inboundState.${s}`) }))}
              placeholder={t('common.all')}
              value={values.state}
              onChange={(e) => update({ state: e.target.value })}
            />
          )}
        </Field>
        <Field label={t('inbound.fields.eventId')}>
          {(props) => <Input {...props} dir="ltr" value={values.eventId} onChange={(e) => update({ eventId: e.target.value.trim() })} />}
        </Field>
        {isFiltered && (
          <Button size="sm" variant="ghost" onClick={clear}>
            {t('common.clearFilters')}
          </Button>
        )}
      </form>
      {replay.isError && <ActionError error={replay.error} title={t('inbound.replayFailed')} onReload={() => void query.refetch()} />}
      {query.isError ? (
        <LoadError error={query.error} title={t('inbound.loadFailed')} onRetry={() => void query.refetch()} />
      ) : (
        <>
          <DataTable columns={columns} rows={rows} getRowId={(m) => m.receiptId} isLoading={query.isPending} empty={<EmptyState title={t('inbound.empty')} />} caption={t('inbound.title')} />
          {query.hasNextPage && (
            <div className={styles.more}>
              <Button isLoading={query.isFetchingNextPage} onClick={() => void query.fetchNextPage()}>
                {t('common.loadMore')}
              </Button>
            </div>
          )}
        </>
      )}
      <InboundDetailsDialog receiptId={opened} onClose={() => setOpened(null)} />
    </div>
  );
}
