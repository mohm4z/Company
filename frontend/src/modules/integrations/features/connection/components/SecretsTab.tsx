import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConnectionDto } from '@shared/api/generated/integration/model';
import { formatDateTime } from '@shared/lib/format';
import { Badge, Button, DataTable, Dialog, Field, Input, type Column } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { allows } from '../../../shared/lib/requests';
import { useSetSecretMutation } from '../api/useConnectionMutations';
import styles from './Tabs.module.scss';

export interface SecretsTabProps {
  connection: ConnectionDto;
  /** Every secret the connector needs (some may not be set yet). */
  secretNames: readonly string[];
  onReload: () => void;
}

interface SecretRow {
  name: string;
  isSet: boolean;
  updatedAtUtc: string | null;
}

/** The connection's secrets: set or not and since when. A value is only ever sent, never shown or read back. */
export function SecretsTab({ connection, secretNames, onReload }: SecretsTabProps) {
  const { t, i18n } = useTranslation('integrations');
  const [editing, setEditing] = useState<string | null>(null);
  const names = [...new Set([...secretNames, ...connection.secrets.map((s) => s.name)])];
  const rows: SecretRow[] = names.map((name) => connection.secrets.find((s) => s.name === name) ?? { name, isSet: false, updatedAtUtc: null });
  const canSet = allows(connection, 'setSecrets');

  const columns: Column<SecretRow>[] = [
    { key: 'name', header: t('secrets.fields.name'), cell: (s) => <bdi dir="ltr" className={styles.code}>{s.name}</bdi> },
    {
      key: 'state',
      header: t('secrets.fields.state'),
      cell: (s) =>
        s.isSet ? (
          <span>
            <Badge tone="success">{t('secrets.set')}</Badge> {s.updatedAtUtc && t('secrets.setOn', { at: formatDateTime(s.updatedAtUtc, i18n.language) })}
          </span>
        ) : (
          <Badge tone="warning">{t('secrets.notSet')}</Badge>
        ),
    },
    {
      key: 'actions',
      header: t('common.actionsColumn'),
      align: 'end',
      cell: (s) =>
        canSet && (
          <Button size="sm" onClick={() => setEditing(s.name)} aria-label={`${s.isSet ? t('secrets.replace') : t('secrets.setAction')} ${s.name}`}>
            {s.isSet ? t('secrets.replace') : t('secrets.setAction')}
          </Button>
        ),
    },
  ];

  return (
    <div className={styles.panel}>
      <p className={styles.note}>{t('secrets.hint')}</p>
      <DataTable columns={columns} rows={rows} getRowId={(s) => s.name} caption={t('connection.tabs.secrets')} />
      {editing && <SecretDialog connection={connection} name={editing} onClose={() => setEditing(null)} onReload={onReload} />}
    </div>
  );
}

function SecretDialog({ connection, name, onClose, onReload }: { connection: ConnectionDto; name: string; onClose: () => void; onReload: () => void }) {
  const { t } = useTranslation('integrations');
  const [value, setValue] = useState('');
  const save = useSetSecretMutation(connection.id);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!value) return;
    save.mutate({ version: connection.version, name, value }, { onSuccess: onClose });
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={t('secrets.dialogTitle', { name })}
      footer={
        <>
          <Button onClick={onClose}>{t('common:actions.cancel')}</Button>
          <Button type="submit" form="secret-form" variant="primary" isLoading={save.isPending} disabled={!value}>
            {t('common:actions.save')}
          </Button>
        </>
      }
    >
      <form id="secret-form" className={styles.panel} onSubmit={submit}>
        <Field label={t('secrets.value')} hint={t('secrets.valueHint')} required>
          {(props) => (
            <Input {...props} type="password" autoComplete="new-password" dir="ltr" value={value} onChange={(e) => setValue(e.target.value)} />
          )}
        </Field>
        {save.isError && <ActionError error={save.error} title={t('secrets.saveFailed')} onReload={onReload} />}
      </form>
    </Dialog>
  );
}
