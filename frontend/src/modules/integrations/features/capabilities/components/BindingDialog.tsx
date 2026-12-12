import { useState, type FormEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { BindingDto } from '@shared/api/generated/integration/model';
import { Button, Dialog, Field, Select, type SelectOption } from '@shared/ui';
import { ActionError } from '../../../shared/components/ActionError';
import { useSetBindingMutation } from '../api/useSetBindingMutation';
import styles from './BindingDialog.module.scss';

export interface BindingDialogProps {
  binding: BindingDto;
  /** Connections whose connector serves this capability. */
  connectionOptions: readonly SelectOption[];
  onClose: () => void;
  onReload: () => void;
}

/** Change which connection serves a capability, or turn the binding off. */
export function BindingDialog({ binding, connectionOptions, onClose, onReload }: BindingDialogProps) {
  const { t } = useTranslation('integrations');
  const [connectionId, setConnectionId] = useState(binding.connectionId ?? '');
  const [enabled, setEnabled] = useState(binding.connectionId ? binding.enabled : true);
  const save = useSetBindingMutation();

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!connectionId) return;
    save.mutate({ capabilityId: binding.capabilityId, connectionId, enabled, version: binding.version }, { onSuccess: onClose });
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={t('capabilities.dialogTitle', { capability: binding.capabilityId })}
      footer={
        <>
          <Button onClick={onClose}>{t('common:actions.cancel')}</Button>
          <Button type="submit" form="binding-form" variant="primary" isLoading={save.isPending} disabled={!connectionId}>
            {t('common:actions.save')}
          </Button>
        </>
      }
    >
      <form id="binding-form" className={styles.form} onSubmit={submit}>
        <Field label={t('capabilities.fields.connection')} required hint={connectionOptions.length === 0 ? t('capabilities.noConnection') : undefined}>
          {(props) => (
            <Select {...props} options={connectionOptions} placeholder={t('capabilities.choose')} value={connectionId} onChange={(e) => setConnectionId(e.target.value)} />
          )}
        </Field>
        <label className={styles.check}>
          <input type="checkbox" checked={enabled} onChange={(e) => setEnabled(e.target.checked)} />
          {t('capabilities.fields.enabled')}
        </label>
        {save.isError && <ActionError error={save.error} title={t('capabilities.saveFailed')} onReload={onReload} />}
      </form>
    </Dialog>
  );
}
